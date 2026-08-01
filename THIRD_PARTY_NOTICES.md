# Third-Party Components

Kiskadee's source project references NuGet dependencies, and the full release bundle contains third-party executables and a local language model. These components are not authored by the Kiskadee project and remain governed by their respective upstream licenses and model terms. The release archive includes a `THIRD_PARTY_LICENSES` folder with the corresponding license texts and provenance notes.

## Source Dependencies

- [Html Agility Pack](https://html-agility-pack.net/) - HTML parsing
- [QRCoder](https://github.com/codebude/QRCoder) - QR-code generation
- [System.Speech](https://www.nuget.org/packages/System.Speech) - Windows speech integration

Exact package versions are recorded in `Kiskadee/Kiskadee.csproj` and generated NuGet assets.

## Full-Bundle Components

- [FFmpeg](https://ffmpeg.org/) - WAV-to-MP3 conversion. The Windows binary identifies itself as FFmpeg 8.1.1 essentials build from [gyan.dev](https://www.gyan.dev/ffmpeg/builds/), source commit `239f2c733d`, and reports GPL/version-3 build flags. Review the [FFmpeg legal information](https://ffmpeg.org/legal.html) and the build distributor's license/source information.
- [llama.cpp](https://github.com/ggml-org/llama.cpp) - optional local model runtime. The bundled runtime reports build `9902` (`55edb2de4`) and includes LLVM's OpenMP runtime.
- [Qwen2.5-1.5B-Instruct-GGUF](https://huggingface.co/Qwen/Qwen2.5-1.5B-Instruct-GGUF) - optional local copy-editor model under Apache-2.0. The bundled `Q4_K_M` file is 1,117,320,736 bytes with SHA-256 `6a1a2eb6d15622bf3c96857206351ba97e1af16c30d7a74ee38970e434e9407e`.

## Optional Component Not Bundled

[Piper](https://github.com/rhasspy/piper) remains supported as a user-supplied local neural text-to-speech runtime, but the public full bundle does not include Piper or voice models. Runtime dependencies and voices have separate licenses and dataset terms; review and preserve the selected voice's model card from the [Piper voices repository](https://huggingface.co/rhasspy/piper-voices).

The presence of this notice does not replace any license text, source offer, attribution, or model term required by an upstream component. Release maintainers should preserve upstream notices when replacing or redistributing bundled files.
