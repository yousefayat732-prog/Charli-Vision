# Charli Vision 12.6.5 - FLUID PULSE

- Smooth closed cubic Bezier visualizer with bounded geometry and frequency-dependent wave widths.
- HYPER PULSE stereo DSP, original audio sensitivity and Smooth profile retained.
- Real-music file A/B: 592 rendered pairs; identical measured band maxima.
- Optimized candidate: 203 developer self-tests passed; all nine live performance cases met the per-case tolerance in the controlled comparison.
- Local QA distribution: 202 self-tests passed; Spotify, lyrics, settings and authenticated update-feed checks passed.

Known limitations: global hotkey delivery across external windows was not verified due Windows input restrictions. Live audio motion through the G435 endpoint was not verified because loopback returned silence. Physical 180 FPS presentation is not verified. The owner accepted these outstanding functional acceptance limitations for this release. Installer is not Authenticode-signed; Windows may show a SmartScreen warning. Update feed and delivery artifacts are protected by the existing detached RSA-PSS signatures.