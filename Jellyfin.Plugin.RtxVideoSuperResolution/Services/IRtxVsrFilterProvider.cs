namespace Jellyfin.Plugin.RtxVideoSuperResolution.Services
{
    public interface IRtxVsrFilterProvider
    {
        /// <summary>True when the patched ffmpeg binary and the NGX runtime DLL are in place.</summary>
        bool IsFilterAvailable();

        /// <summary>Path of the ffmpeg binary that contains the compiled-in rtx_vsr filter.</summary>
        string GetFfmpegPath();

        /// <summary>Path of nvngx_vsr.dll deployed next to the ffmpeg binary.</summary>
        string GetVsrDllPath();

        /// <summary>Deploys nvngx_vsr.dll next to the ffmpeg binary and adds it to the DLL search path.</summary>
        void DeployFilter();
    }
}
