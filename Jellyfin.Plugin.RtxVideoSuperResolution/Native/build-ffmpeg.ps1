<#
.SYNOPSIS
    Patches jellyfin-ffmpeg with the RTX VSR filter and builds it.

.DESCRIPTION
    FFmpeg has no runtime mechanism to load external filter DLLs, and the
    internal symbols a filter needs (ff_filter_frame, ff_get_video_buffer,
    FilterLink, ...) are not exported from the shared libavfilter. The
    only viable integration is compiling vf_rtx_vsr.c into jellyfin-ffmpeg
    itself. This script:

      1. Copies vf_rtx_vsr.c into <FfmpegSrc>\libavfilter
      2. Registers it in configure, libavfilter\Makefile, libavfilter\allfilters.c
      3. Runs ./configure (clang-cl toolchain) with the RTX Video SDK on the
         include/link paths and the CUDA toolkit include path
      4. With -VerifyOnly, compiles just libavfilter/vf_rtx_vsr.o;
         otherwise runs a full build

    The plugin then deploys the resulting ffmpeg binaries plus nvngx_vsr.dll
    (from the SDK bin/Windows/x64/rel) next to the Jellyfin ffmpeg binary.

.EXAMPLE
    .\build-ffmpeg.ps1 -VerifyOnly

.EXAMPLE
    .\build-ffmpeg.ps1   # full ffmpeg build
#>

param(
    [string]$FfmpegSrc = "E:\work\jellyfin-ffmpeg",
    [string]$SdkPath = $env:NV_RTX_VIDEO_SDK,
    [string]$CudaInclude = "C:\Program Files\NVIDIA GPU Computing Toolkit\CUDA\v12.5\include",
    [switch]$VerifyOnly,
    [switch]$Clean
)

$ErrorActionPreference = "Stop"

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Definition
$filterSrc = Join-Path $scriptDir "vf_rtx_vsr.c"

Write-Host "=== RTX VSR jellyfin-ffmpeg patch+build ===" -ForegroundColor Cyan

if (-not (Test-Path $filterSrc)) { Write-Error "vf_rtx_vsr.c not found at $filterSrc"; exit 1 }
if (-not $SdkPath -or -not (Test-Path $SdkPath)) { Write-Error "RTX Video SDK not found. Set NV_RTX_VIDEO_SDK."; exit 1 }
if (-not (Test-Path $FfmpegSrc)) { Write-Error "jellyfin-ffmpeg source not found at $FfmpegSrc"; exit 1 }
if (-not (Test-Path "$SdkPath\lib\Windows\x64\nvsdk_ngx_s.lib")) { Write-Error "nvsdk_ngx_s.lib not found under $SdkPath"; exit 1 }

Write-Host "ffmpeg source : $FfmpegSrc"
Write-Host "RTX SDK       : $SdkPath"
Write-Host "CUDA include  : $CudaInclude"

# --- 1. copy filter source -------------------------------------------------
$dstFilter = Join-Path $FfmpegSrc "libavfilter\vf_rtx_vsr.c"
Copy-Item $filterSrc -Destination $dstFilter -Force
Write-Host "Copied vf_rtx_vsr.c -> libavfilter\vf_rtx_vsr.c" -ForegroundColor Green

# --- 2. idempotent registration patches ------------------------------------
function Patch-File([string]$path, [string]$marker, [string]$insert) {
    $content = Get-Content $path -Raw
    if ($content -match [regex]::Escape($marker)) {
        if ($content -match [regex]::Escape($insert.Trim())) { return }
        $content = $content -replace [regex]::Escape($marker), "$marker`n$insert"
        Set-Content -Path $path -Value $content -NoNewline -Encoding utf8
        Write-Host "Patched $path" -ForegroundColor Green
    } else {
        Write-Warning "Marker not found in $path : $marker"
    }
}

Patch-File (Join-Path $FfmpegSrc "configure") 'scale_cuda_filter_deps_any="cuda_nvcc cuda_llvm"' 'rtx_vsr_filter_deps=""'
Patch-File (Join-Path $FfmpegSrc "libavfilter\Makefile") 'OBJS-$(CONFIG_SCALE_FILTER)' 'OBJS-$(CONFIG_RTX_VSR_FILTER)                   += vf_rtx_vsr.o'
Patch-File (Join-Path $FfmpegSrc "libavfilter\allfilters.c") 'extern const FFFilter ff_vf_scale_cuda;' 'extern const FFFilter ff_vf_rtx_vsr;'

# --- 3. configure -----------------------------------------------------------
$buildDir = Join-Path $FfmpegSrc "build-rtxvsr"
if ($Clean -and (Test-Path $buildDir)) { Remove-Item $buildDir -Recurse -Force }
if (-not (Test-Path $buildDir)) { New-Item -ItemType Directory -Path $buildDir | Out-Null }

# out-of-tree build keeps the source tree clean apart from the patched files
$ngxLib = Join-Path $SdkPath "lib\Windows\x64\nvsdk_ngx_s.lib"
$configureArgs = @(
    "--toolchain=clang-cl",
    "--extra-cflags=-I`"$SdkPath\include`" -I`"$CudaInclude`"",
    "--extra-cxxflags=-I`"$SdkPath\include`" -I`"$CudaInclude`"",
    "--extra-libs=`"$ngxLib\"",
    "--disable-doc",
    "--disable-ffplay",
    "--disable-ffprobe",
    "--enable-shared",
    "--enable-gpl"
)

Push-Location $buildDir
try {
    Write-Host "Configuring ffmpeg (clang-cl)..." -ForegroundColor Cyan
    $env:Path = [System.Environment]::GetEnvironmentVariable("Path", "Machine") + ";" +
                [System.Environment]::GetEnvironmentVariable("Path", "User") + ";C:\Program Files\LLVM\bin"
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = "bash"
    $psi.Arguments = "-lc `"cd '$buildDir' && '$FfmpegSrc/configure' $($configureArgs -join ' ')`""
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.UseShellExecute = $false
    $p = [System.Diagnostics.Process]::Start($psi)
    $out = $p.StandardOutput.ReadToEnd()
    $err = $p.StandardError.ReadToEnd()
    $p.WaitForExit()
    Write-Host $out
    if ($err) { Write-Host $err }
    if ($p.ExitCode -ne 0) { Write-Error "configure failed with exit code $($p.ExitCode)"; exit 1 }

    # --- 4. build ------------------------------------------------------------
    if ($VerifyOnly) {
        Write-Host "Compiling libavfilter/vf_rtx_vsr.o only..." -ForegroundColor Cyan
        $target = "libavfilter/vf_rtx_vsr.o"
    } else {
        Write-Host "Full build..." -ForegroundColor Cyan
        $target = "-j8"
    }
    $psi2 = New-Object System.Diagnostics.ProcessStartInfo
    $psi2.FileName = "bash"
    $psi2.Arguments = "-lc `"cd '$buildDir' && make $target`""
    $psi2.RedirectStandardOutput = $true
    $psi2.RedirectStandardError = $true
    $psi2.UseShellExecute = $false
    $p2 = [System.Diagnostics.Process]::Start($psi2)
    $out2 = $p2.StandardOutput.ReadToEnd()
    $err2 = $p2.StandardError.ReadToEnd()
    $p2.WaitForExit()
    Write-Host $out2
    if ($err2) { Write-Host $err2 }
    if ($p2.ExitCode -ne 0) { Write-Error "build failed with exit code $($p2.ExitCode)"; exit 1 }

    if ($VerifyOnly) {
        $obj = Join-Path $buildDir "libavfilter\vf_rtx_vsr.o"
        if (Test-Path $obj) {
            Write-Host "VERIFY OK: $obj" -ForegroundColor Green
        } else {
            Write-Error "vf_rtx_vsr.o was not produced"
            exit 1
        }
    } else {
        Write-Host "Build complete. Binaries in $buildDir" -ForegroundColor Green
    }
}
finally {
    Pop-Location
}
