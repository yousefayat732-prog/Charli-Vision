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
- Die Runtime wird getrennt eingerichtet. Python-Abhängigkeiten sind in LocalAlignment/requirements-lock.txt festgelegt; die vollständigen Lizenztexte der lokal installierten Pakete verbleiben bei diesen Paketen. Die vollständige Lizenzprüfung transitiver und nativer Komponenten ist ein separates Release-Gate.
