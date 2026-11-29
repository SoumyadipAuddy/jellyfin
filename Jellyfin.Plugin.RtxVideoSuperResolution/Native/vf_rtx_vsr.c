/*
 * vf_rtx_vsr.c - NVIDIA RTX Video Super Resolution FFmpeg filter
 *
 * Wraps the NVIDIA RTX Video SDK (NGX) CUDA VSR API as an in-tree FFmpeg
 * video filter. Designed to be compiled into jellyfin-ffmpeg (8.1.x,
 * libavfilter 11). The filter operates entirely on GPU: it accepts
 * AV_PIX_FMT_CUDA frames whose underlying sw format is an 8-bit RGB32
 * variant (bgra/rgba/argb/abgr), runs VSR, and emits a frame of the same
 * format and dimensions.
 *
 * Suggested filter chain (see EncodingHelper.cs):
 *   scale_cuda=<target>:format=bgra -> rtx_vsr=quality=<0..3> -> scale_cuda=iw:ih:format=nv12
 *
 * Build requirements (patch into jellyfin-ffmpeg):
 *   - RTX Video SDK v1.1.0+ headers on the include path
 *   - nvsdk_ngx_s.lib linked into libavfilter (or ffmpeg)
 *   - nvngx_vsr.dll deployed next to ffmpeg.exe at runtime
 */

#include <stddef.h>
#include <stdint.h>
#include <string.h>

#include <cuda.h>

#include "libavutil/buffer.h"
#include "libavutil/common.h"
#include "libavutil/hwcontext.h"
#include "libavutil/internal.h"
#include "libavutil/hwcontext_cuda.h"
#include "libavutil/hwcontext_cuda_internal.h"
#include "libavutil/log.h"
#include "libavutil/opt.h"
#include "libavutil/pixdesc.h"

#include "avfilter.h"
#include "filters.h"
#include "video.h"

/*
 * The NGX SDK headers are C-compatible except that nvsdk_ngx_defs_vsr.h
 * uses an unguarded `constexpr` for NVSDK_NGX_Feature_VSR. Map it to a
 * plain const variable when compiling as C.
 */
#ifndef __cplusplus
#define constexpr const
#endif

#include "nvsdk_ngx.h"
#include "nvsdk_ngx_defs_vsr.h"
#include "nvsdk_ngx_helpers.h"
#include "nvsdk_ngx_helpers_vsr.h"

#undef constexpr

/* Any non-zero application id works; NGX uses it for telemetry/paths only. */
#define RTX_VSR_APP_ID 0x4A454C4C46494E00ULL /* "JELLYFIN\0" */

static const wchar_t *rtx_vsr_app_path = L"";

typedef struct RtxVsrContext {
    /* Must be the first member: libavfilter writes the AVClass here. */
    const AVClass *av_class;

    int quality; /* 0=Bicubic, 1=Low, 2=Medium, 3=High */

    AVBufferRef *frames_ctx;       /* input/output hw frames context (ref) */
    AVCUDADeviceContext *hwctx;    /* not owned */

    NVSDK_NGX_Parameter *ngx_params;
    NVSDK_NGX_Handle *vsr_handle;
    int ngx_acquired; /* this instance holds one reference on the process-wide NGX init */
} RtxVsrContext;

/*
 * Process-wide NGX lifetime. NGX is a per-process singleton; refcount the
 * Init/Shutdown calls so multiple filter instances (and graphs) coexist.
 */
static int ngx_ref_count;

static int rtx_vsr_ngx_ensure_init(AVFilterContext *ctx)
{
    NVSDK_NGX_Result res;

    if (ngx_ref_count > 0) {
        ngx_ref_count++;
        return 0;
    }

    res = NVSDK_NGX_CUDA_Init(RTX_VSR_APP_ID, rtx_vsr_app_path, NVSDK_NGX_Version_API);
    if (res != NVSDK_NGX_Result_Success) {
        av_log(ctx, AV_LOG_ERROR, "NVSDK_NGX_CUDA_Init failed: %d\n", res);
        return AVERROR_EXTERNAL;
    }
    ngx_ref_count++;
    av_log(ctx, AV_LOG_INFO, "RTX VSR: NGX CUDA initialized\n");
    return 0;
}

static void rtx_vsr_ngx_release(AVFilterContext *ctx)
{
    if (--ngx_ref_count > 0)
        return;
    if (NVSDK_NGX_CUDA_Shutdown() != NVSDK_NGX_Result_Success)
        av_log(ctx, AV_LOG_WARNING, "NVSDK_NGX_CUDA_Shutdown failed\n");
}

static int format_supported(enum AVPixelFormat fmt)
{
    return fmt == AV_PIX_FMT_BGRA ||
           fmt == AV_PIX_FMT_RGBA ||
           fmt == AV_PIX_FMT_ARGB ||
           fmt == AV_PIX_FMT_ABGR;
}

static av_cold int rtx_vsr_uninit(AVFilterContext *ctx)
{
    RtxVsrContext *s = ctx->priv;

    if (s->vsr_handle) {
        NVSDK_NGX_CUDA_ReleaseFeature(s->vsr_handle);
        s->vsr_handle = NULL;
    }
    if (s->ngx_params) {
        NVSDK_NGX_CUDA_DestroyParameters(s->ngx_params);
        s->ngx_params = NULL;
    }
    if (s->ngx_acquired) {
        rtx_vsr_ngx_release(ctx);
        s->ngx_acquired = 0;
    }
    av_buffer_unref(&s->frames_ctx);

    return 0;
}

static av_cold int rtx_vsr_config_props(AVFilterLink *outlink)
{
    AVFilterContext *ctx = outlink->src;
    RtxVsrContext *s = ctx->priv;
    FilterLink *inl = ff_filter_link(ctx->inputs[0]);
    FilterLink *outl = ff_filter_link(outlink);

    AVHWFramesContext *in_frames_ctx;
    NVSDK_NGX_Result res;
    unsigned int available = 0;
    unsigned int min_driver_major = 0, min_driver_minor = 0;
    NVSDK_NGX_CUDA_VSRCreate_Params create_params;
    int ret;

    if (!inl->hw_frames_ctx) {
        av_log(ctx, AV_LOG_ERROR, "rtx_vsr: input link has no hw frames context\n");
        return AVERROR(EINVAL);
    }
    in_frames_ctx = (AVHWFramesContext *)inl->hw_frames_ctx->data;

    if (in_frames_ctx->format != AV_PIX_FMT_CUDA) {
        av_log(ctx, AV_LOG_ERROR, "rtx_vsr: input is not a CUDA frame\n");
        return AVERROR(EINVAL);
    }
    if (!format_supported(in_frames_ctx->sw_format)) {
        av_log(ctx, AV_LOG_ERROR, "rtx_vsr: unsupported input format %s (supported: bgra, rgba, argb, abgr)\n",
               av_get_pix_fmt_name(in_frames_ctx->sw_format));
        return AVERROR(ENOSYS);
    }

    s->hwctx = (AVCUDADeviceContext *)in_frames_ctx->device_ctx->hwctx;

    ret = rtx_vsr_ngx_ensure_init(ctx);
    if (ret < 0)
        return ret;
    s->ngx_acquired = 1;

    if (!s->ngx_params) {
        res = NVSDK_NGX_CUDA_GetCapabilityParameters(&s->ngx_params);
        if (res != NVSDK_NGX_Result_Success) {
            av_log(ctx, AV_LOG_ERROR, "rtx_vsr: GetCapabilityParameters failed: %d\n", res);
            return AVERROR_EXTERNAL;
        }
    }

    res = NVSDK_NGX_Parameter_GetUI(s->ngx_params, NVSDK_NGX_Parameter_VSR_Available, &available);
    if (res != NVSDK_NGX_Result_Success || !available) {
        av_log(ctx, AV_LOG_ERROR, "rtx_vsr: VSR not available (result=%d, available=%u)\n",
               res, available);
        return AVERROR(ENOTSUP);
    }

    NVSDK_NGX_Parameter_GetUI(s->ngx_params, NVSDK_NGX_Parameter_VSR_MinDriverVersionMajor, &min_driver_major);
    NVSDK_NGX_Parameter_GetUI(s->ngx_params, NVSDK_NGX_Parameter_VSR_MinDriverVersionMinor, &min_driver_minor);
    av_log(ctx, AV_LOG_INFO, "rtx_vsr: VSR available, minimum driver %u.%u, quality=%d\n",
           min_driver_major, min_driver_minor, s->quality);

    memset(&create_params, 0, sizeof(create_params));
    create_params.InCUContext = s->hwctx->cuda_ctx;
    create_params.InCUStream  = s->hwctx->stream;

    res = NGX_CUDA_CREATE_VSR(&s->vsr_handle, s->ngx_params, &create_params);
    if (res != NVSDK_NGX_Result_Success) {
        av_log(ctx, AV_LOG_ERROR, "rtx_vsr: VSR feature creation failed: %d\n", res);
        return AVERROR_EXTERNAL;
    }

    outlink->w = inl->w;
    outlink->h = inl->h;
    outlink->sample_aspect_ratio = inl->sample_aspect_ratio;
    outlink->time_base = inl->time_base;

    av_buffer_unref(&s->frames_ctx);
    s->frames_ctx = av_buffer_ref(inl->hw_frames_ctx);
    if (!s->frames_ctx)
        return AVERROR(ENOMEM);

    outl->hw_frames_ctx = av_buffer_ref(inl->hw_frames_ctx);
    if (!outl->hw_frames_ctx) {
        av_buffer_unref(&s->frames_ctx);
        return AVERROR(ENOMEM);
    }

    av_log(ctx, AV_LOG_INFO, "rtx_vsr: configured %dx%d %s -> %dx%d %s (quality=%d)\n",
           inl->w, inl->h, av_get_pix_fmt_name(in_frames_ctx->sw_format),
           outl->w, outl->h, av_get_pix_fmt_name(in_frames_ctx->sw_format), s->quality);
    return 0;
}

static int rtx_vsr_filter_frame(AVFilterLink *inlink, AVFrame *in)
{
    AVFilterContext *ctx = inlink->dst;
    RtxVsrContext *s = ctx->priv;
    AVFilterLink *outlink = ctx->outputs[0];
    CudaFunctions *cu = s->hwctx->internal->cuda_dl;

    AVFrame *out = NULL;
    CUtexObject in_tex = 0;
    CUsurfObject out_surf = 0;
    CUresult cu_res;
    NVSDK_NGX_Result ngx_res;
    int ret = 0;

    if (!s->vsr_handle) {
        av_log(ctx, AV_LOG_ERROR, "rtx_vsr: not configured\n");
        av_frame_free(&in);
        return AVERROR(EINVAL);
    }

    out = av_frame_alloc();
    if (!out) {
        av_frame_free(&in);
        return AVERROR(ENOMEM);
    }
    ret = av_hwframe_get_buffer(s->frames_ctx, out, 0);
    if (ret < 0) {
        av_frame_free(&in);
        av_frame_free(&out);
        return ret;
    }

    out->width  = in->width;
    out->height = in->height;
    av_frame_copy_props(out, in);

    cu_res = cu->cuCtxPushCurrent(s->hwctx->cuda_ctx);
    if (cu_res != CUDA_SUCCESS) {
        av_log(ctx, AV_LOG_ERROR, "rtx_vsr: cuCtxPushCurrent failed: %d\n", cu_res);
        ret = AVERROR_EXTERNAL;
        goto fail;
    }

    {
        CUDA_RESOURCE_DESC res_desc = {
            .resType = CU_RESOURCE_TYPE_PITCH2D,
            .res.pitch2D = {
                .format       = CU_AD_FORMAT_UNSIGNED_INT8,
                .numChannels  = 4,
                .devPtr       = (CUdeviceptr)in->data[0],
                .pitchInBytes = (size_t)in->linesize[0],
                .width        = in->width,
                .height       = in->height,
            },
        };
        CUDA_TEXTURE_DESC tex_desc = {
            .addressMode = { CU_TR_ADDRESS_MODE_CLAMP, CU_TR_ADDRESS_MODE_CLAMP, CU_TR_ADDRESS_MODE_CLAMP },
            .filterMode  = CU_TR_FILTER_MODE_LINEAR,
            .flags       = 0,
        };

        cu_res = cu->cuTexObjectCreate(&in_tex, &res_desc, &tex_desc, NULL);
        if (cu_res != CUDA_SUCCESS) {
            av_log(ctx, AV_LOG_ERROR, "rtx_vsr: cuTexObjectCreate failed: %d\n", cu_res);
            ret = AVERROR_EXTERNAL;
            goto fail_pop;
        }

        CUDA_RESOURCE_DESC out_res_desc = {
            .resType = CU_RESOURCE_TYPE_PITCH2D,
            .res.pitch2D = {
                .format       = CU_AD_FORMAT_UNSIGNED_INT8,
                .numChannels  = 4,
                .devPtr       = (CUdeviceptr)out->data[0],
                .pitchInBytes = (size_t)out->linesize[0],
                .width        = out->width,
                .height       = out->height,
            },
        };

        cu_res = cu->cuSurfObjectCreate(&out_surf, &out_res_desc);
        if (cu_res != CUDA_SUCCESS) {
            av_log(ctx, AV_LOG_ERROR, "rtx_vsr: cuSurfObjectCreate failed: %d\n", cu_res);
            cu->cuTexObjectDestroy(in_tex);
            in_tex = 0;
            ret = AVERROR_EXTERNAL;
            goto fail_pop;
        }

        {
            NVSDK_NGX_CUDA_VSR_Eval_Params eval_params;
            memset(&eval_params, 0, sizeof(eval_params));
            eval_params.pInput = (void *)in_tex;
            eval_params.pOutput = (void *)out_surf;
            eval_params.InputSubrectBase = (NVSDK_NGX_Coordinates){0, 0};
            eval_params.InputSubrectSize = (NVSDK_NGX_Dimensions){(unsigned int)in->width, (unsigned int)in->height};
            eval_params.OutputSubrectBase = (NVSDK_NGX_Coordinates){0, 0};
            eval_params.OutputSubrectSize = (NVSDK_NGX_Dimensions){(unsigned int)out->width, (unsigned int)out->height};
            eval_params.QualityLevel = (NVSDK_NGX_VSR_QualityLevel)s->quality;

            ngx_res = NGX_CUDA_EVALUATE_VSR(s->vsr_handle, s->ngx_params, &eval_params);
            if (ngx_res != NVSDK_NGX_Result_Success) {
                av_log(ctx, AV_LOG_ERROR, "rtx_vsr: VSR evaluate failed: %d\n", ngx_res);
                ret = AVERROR_EXTERNAL;
                goto fail_pop;
            }

            cu_res = cu->cuStreamSynchronize(s->hwctx->stream);
            if (cu_res != CUDA_SUCCESS) {
                av_log(ctx, AV_LOG_ERROR, "rtx_vsr: cuStreamSynchronize failed: %d\n", cu_res);
                ret = AVERROR_EXTERNAL;
                goto fail_pop;
            }
        }

    fail_pop:
        cu->cuCtxPopCurrent(NULL);
        if (in_tex)
            cu->cuTexObjectDestroy(in_tex);
        if (out_surf)
            cu->cuSurfObjectDestroy(out_surf);
    }

    if (ret < 0)
        goto fail;

    av_frame_free(&in);
    return ff_filter_frame(outlink, out);

fail:
    av_frame_free(&in);
    av_frame_free(&out);
    return ret;
}

static AVFrame *rtx_vsr_get_video_buffer(AVFilterLink *inlink, int w, int h)
{
    RtxVsrContext *s = inlink->dst->priv;

    return s->frames_ctx ?
        ff_default_get_video_buffer(inlink, w, h) :
        ff_null_get_video_buffer(inlink, w, h);
}

#define OFFSET(x) offsetof(RtxVsrContext, x)
#define FLAGS (AV_OPT_FLAG_FILTERING_PARAM | AV_OPT_FLAG_VIDEO_PARAM)

static const AVOption rtx_vsr_options[] = {
    { "quality", "VSR quality level: 0=bicubic, 1=low, 2=medium, 3=high", OFFSET(quality), AV_OPT_TYPE_INT, { .i64 = 2 }, 0, 3, FLAGS },
    { NULL },
};

AVFILTER_DEFINE_CLASS(rtx_vsr);

static const AVFilterPad rtx_vsr_inputs[] = {
    {
        .name         = "default",
        .type         = AVMEDIA_TYPE_VIDEO,
        .filter_frame = rtx_vsr_filter_frame,
        .get_buffer.video = rtx_vsr_get_video_buffer,
    },
};

static const AVFilterPad rtx_vsr_outputs[] = {
    {
        .name         = "default",
        .type         = AVMEDIA_TYPE_VIDEO,
        .config_props = rtx_vsr_config_props,
    },
};

const FFFilter ff_vf_rtx_vsr = {
    .p.name        = "rtx_vsr",
    .p.description = NULL_IF_CONFIG_SMALL("NVIDIA RTX Video Super Resolution (VSR)"),
    .p.priv_class  = &rtx_vsr_class,

    .init          = NULL,
    .uninit        = rtx_vsr_uninit,

    .priv_size     = sizeof(RtxVsrContext),

    FILTER_INPUTS(rtx_vsr_inputs),
    FILTER_OUTPUTS(rtx_vsr_outputs),

    FILTER_SINGLE_PIXFMT(AV_PIX_FMT_CUDA),

    .flags_internal = FF_FILTER_FLAG_HWFRAME_AWARE,
};
