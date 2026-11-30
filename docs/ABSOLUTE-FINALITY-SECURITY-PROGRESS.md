# V12.3 model security / runtime checkpoint

Base: e52bed2a22ef6b27848eb1f4994f0b605873f686. Separate QA workspace; no production installation or signing change.

- Eight Faster-Whisper model revisions and five TorchAudio alignment checkpoints pinned by SHA-256. Three existing ASR models and English alignment checkpoint tested. Optional vocal checkpoint remains pinned.
- Replaced WhisperX dependency chain with bounded TorchAudio CTC alignment. Python 3.11.18, PyTorch 2.15.0+cpu, TorchAudio 2.11.0+cpu; 29 locked dependencies with hashes. uv pip check and OSV query of exact 29 PyPI versions returned no findings; native components, Python and .NET require separate review.
- Old runtime rejected before inference; isolated runtime repair required. Actual CPU and GTX 1070 Ti CUDA ASR, English CTC alignment (20/20 words), vocal separation, ASR model guards (7), CTC checkpoint guard (2) and existing vocal/retry checks passed.
- .NET build 0 warnings/errors; self-test, OMNISYNC, GENESIS and actual alignment integration passed. Alignment test initially lacked fixtures in isolated workspace; copied owned test fixtures locally (not included in commit).
- Independent five 25-second reference clips on new runtime: WER en 7.32%, de 21.74%, es 25.45%, en2 28.21%, en3 27.78%; matching-word onset median/P95 ms 92.3/552, 157.6/1668.5, 131.2/489.9, 102.2/1378.9, 80/981.1. Not a timing gate pass; reference clips unchanged, no audio/text artifacts committed. Forced alignment non-English and full real rendering timing remain untested. VoxPopuli language checkpoints have noncommercial license terms.
- No production trust rotation: original private signing key unavailable in checked authorized stores. Manual verified migration and real signed feed updates remain open. No unsigned public stable release.
- Remaining: full runtime repair installer regression, native security review, independent real-word timing/UI/gaming/long-run acceptance, key recovery plan, signed feed and real install. Current production RC2 unchanged.
