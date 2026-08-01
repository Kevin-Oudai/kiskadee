# Kiskadee Project Notes

This directory contains the .NET Windows Forms application. Public documentation is maintained once at the repository root:

- [Project overview](../README.md)
- [User guide](../docs/USER_GUIDE.md)
- [Troubleshooting](../docs/TROUBLESHOOTING.md)
- [Version history](../VERSION.md)

## Developer Quick Start

Requirements:

- Windows
- .NET SDK compatible with `net10.0-windows`

```powershell
dotnet restore .\Kiskadee\Kiskadee.csproj
dotnet build .\Kiskadee\Kiskadee.csproj -c Release
dotnet run --project .\Kiskadee\Kiskadee.csproj
```

Create a self-contained Windows executable:

```powershell
dotnet publish .\Kiskadee\Kiskadee.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

## Optional Runtime Layout

Kiskadee locates optional tools relative to the executable:

```text
Kiskadee.exe
ffmpeg\
  ffmpeg.exe
tools\
  piper\
    piper\
      piper.exe
    voices\
      *.onnx
      *.onnx.json
  ai-editor\
    runtime\
      llama-server.exe
      *.dll
    models\
      qwen2.5-1.5b-instruct-q4_k_m.gguf
```

Generated binaries and runtime bundles are ignored by Git and belong in GitHub release assets. Review [third-party component notices](../THIRD_PARTY_NOTICES.md) before packaging or replacing bundled files.
