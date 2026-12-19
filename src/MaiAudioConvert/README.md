# MaiAudioConvert (helper source)

`MaiAudioConvert.exe` converts a package audio file (mp3/wav/m4a/aac/wma) into the maimai DX
song audio pair (`.acb` + `.awb`) used by MaiDeck's "use package audio" import mode.

It references [XV2-Tools / AcbCore](https://github.com/MuNET-OSS/XV2-Tools) (which bundles VGAudio)
and NAudio. Build instructions:

1. Clone XV2-Tools next to this folder, e.g. `C:\src\MaiAudioConvert` + `C:\src\XV2-Tools`
   (AcbCore needs the `Xv2CoreLib`, `LB_Common/Audio/VGAudio*`, `AcbCore` folders; a sparse checkout works).
2. Adjust the `ProjectReference` path in `MaiAudioConvert.csproj` (`..\XV2-Tools\AcbCore\AcbCore.csproj`).
3. Framework-dependent (slim, ~1.8 MB; needs installed .NET 10 runtime):
   `dotnet publish -c Release -r win-x64 -p:SelfContained=false -p:PublishSingleFile=false -o publish`
   (use `-p:SelfContained=true` for a runtime-bundled build, about 110 MB)
4. Copy `publish\*` to `MaiDeck\app\vendor\MaiAudioConvert\`, plus `nopreview.acb` (from MaiChartManager
   resources; required as the ACB template) and `XV2-Tools-LICENSE.txt`.

Note: a single-file publish of this helper is known to fail loading the embedded AcbFormatHelper.xml
resource, so the folder publish is used. The bundled (slim) build requires the installed
.NET 10 Desktop / NETCore runtime (this PC has 10.0.8). Usage:

    MaiAudioConvert <input.mp3|wav> <output.acb> <nopreview.acb> [paddingSeconds]
    MaiAudioConvert --decode <output.acb> <out.wav>        # verification helper
