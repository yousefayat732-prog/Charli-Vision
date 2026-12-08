# Drittanbieter-Lizenzhinweise

- NAudio 2.2.1: MIT, Mark Heath und Mitwirkende. Lizenz: https://github.com/naudio/NAudio/blob/main/LICENSE
- YamlDotNet 16.3.0: MIT, Antoine Aubry und Mitwirkende. Lizenz: https://github.com/aaubry/YamlDotNet/blob/master/LICENSE
- Microsoft .NET 10/WPF: redistribuierte Laufzeit und Komponenten unter ihren jeweiligen Lizenzbedingungen; https://dotnet.microsoft.com/platform/free
- Inno Setup 6: Installer-Erstellung; https://jrsoftware.org/inno-setup
- Optionale Python-Audiomodelle/-Bibliotheken werden NICHT im Installer verteilt.

Beachte die Copyright- und Lizenzhinweise der mitgelieferten Bibliotheken bei Weitergabe von Installationspaketen.
## Better Lyrics API (optional online cache lookup)
Website: https://betterlyrics.org/
API documentation: https://docs.betterlyrics.org/
Source: https://github.com/better-lyrics/api
CHARLI VISION credits Better Lyrics for its public cache-first lyrics API. This application does not redistribute Better Lyrics server code, API keys, or protected audio. Retrieved lyrics remain subject to their respective copyrights and provider conditions.

## Optional lokale KI (V12.3)
- Faster-Whisper: MIT, Copyright (c) 2023 SYSTRAN; https://github.com/SYSTRAN/faster-whisper/blob/master/LICENSE
- Velopack 1.2.161: MIT, Copyright (c) 2024 Velopack Ltd.; https://github.com/velopack/velopack/blob/develop/LICENSE
- Englischer Wav2Vec2-ASR-Checkpoint (WAV2VEC2_ASR_BASE_960H): MIT; Baevski et al. (2020). https://docs.pytorch.org/audio/stable/generated/torchaudio.pipelines.WAV2VEC2_ASR_BASE_960H.html
- Deutsche, spanische, französische und italienische VoxPopuli-ASR-Checkpoints (VOXPOPULI_ASR_BASE_10K_DE/ES/FR/IT): CC BY-NC 4.0, Wang et al. (2021). Nur nichtkommerzielle Nutzung im Rahmen dieser Modelllizenz; https://creativecommons.org/licenses/by-nc/4.0/ und https://docs.pytorch.org/audio/stable/pipelines.html
- Modellgewichte werden nicht mit diesem Windows-Installer ausgeliefert; optionale Downloads bleiben an die jeweiligen Modelllizenzen gebunden. Die App-Lizenz gewährt keine weitergehenden Rechte an Modellen oder fremden Songtexten.
- Die Runtime wird getrennt eingerichtet. Python-Abhängigkeiten sind in LocalAlignment/requirements-lock.txt festgelegt. Lizenztexte liegen, soweit vom Paket enthalten, bei den Paketen. Für tokenizers 0.23.3 ist der vollständige Apache-2.0-Lizenztext zusätzlich unter third_party_licenses/tokenizers-0.23.3-LICENSE.txt enthalten; Quelle: https://github.com/huggingface/tokenizers/blob/v0.23.3/LICENSE. Die vollständige Lizenzprüfung transitiver und nativer Komponenten ist ein separates Release-Gate.

## Optional Hybrid Demucs — noch nicht abschließend freigegeben
- Tatsächlicher Checkpoint: TorchAudio HDEMUCS_HIGH_MUSDB, `hdemucs_high_musdbhq_only.pt`, 334697255 Bytes, SHA-256 `85ce4420e0852344b816487b4c4bb821bd406376b93bf684b2b76aa56404c46a`. Originalquelle: https://download.pytorch.org/torchaudio/models/hdemucs_high_musdbhq_only.pt
- Modellbeschreibung: https://docs.pytorch.org/audio/master/generated/torchaudio.pipelines.HDEMUCS_HIGH_MUSDB.html
- Demucs-Quellcode: MIT (https://github.com/facebookresearch/demucs). Die dokumentierte Trainingsdatenquelle MUSDB18-HQ steht unter eingeschränkten Bedingungen (https://zenodo.org/records/3338373). Die Lizenz des Codes und die Bedingungen des Datensatzes sind getrennt von den Rechten an den konkreten Modellgewichten zu prüfen. Aus den hier verifizierten Quellen folgt keine abschließende Freigabe der Modellgewichte für öffentliche Weiterverteilung oder jede Nutzungsart. Kein Wechsel in den Stable-Kanal bis zur Klärung. Ein nachträglicher Download allein ist kein Lizenznachweis.

## Windows-Verteilung und optionale Downloads

- Der Windows-Installer liefert keine KI-Modellgewichte und keine separaten Python-, FFmpeg- oder NVIDIA-CUDA-Pakete mit. Die App bezieht die optionale Laufzeit und optionale Modelle getrennt aus ihren jeweiligen Quellen.
- Optionale NVIDIA-Downloads: cuBLAS 12.6.4.1, cuDNN 9.4.0.58 und CUDA Runtime 12.6.77. Bei neuen Installationen der Zusatzbibliotheken werden die unveränderten Lizenztexte der drei Originalpakete unter GenesisCuda12/licenses aufbewahrt. Bestehende Installationen werden nicht automatisch ersetzt. Es gelten die NVIDIA-Bedingungen; dies ist keine Freigabe zur Weiterverteilung.
- Das separat verfügbare TorchAudio-Modell HDEMUCS_HIGH_MUSDB ist nicht Teil des Installers. Aus der Lizenz des Programm-Codes folgt keine Freigabe des konkreten Checkpoints für die kommerzielle Nutzung oder Weitergabe.
- CPU-Bibliotheken aus dem optionalen PyAV-Paket enthalten FFmpeg-Bibliotheken mit eigener Lizenz. Details zu FFmpeg und den Quellen: https://ffmpeg.org/legal.html und https://github.com/PyAV-Org/pyav-ffmpeg.

Anbieterangaben:
https://pypi.org/project/nvidia-cublas-cu12/12.6.4.1/
https://pypi.org/project/nvidia-cudnn-cu12/9.4.0.58/
https://pypi.org/project/nvidia-cuda-runtime-cu12/12.6.77/
https://docs.pytorch.org/audio/master/generated/torchaudio.pipelines.HDEMUCS_HIGH_MUSDB.html
