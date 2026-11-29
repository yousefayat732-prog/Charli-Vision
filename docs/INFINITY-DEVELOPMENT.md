# Project Infinity — development candidate

Not a stable 3.0 release. The recovered 1.7.12 baseline builds independently from a locked NuGet dependency graph. Local validation: 151 passing self-tests, zero failures; WPF window QA, synthetic Word/Line/Plain overlay QA and lyrics coverage checks succeeded on the preceding 150-test build. The first independent GitHub Windows build and self-tests passed (run 46216814495).

Implemented changes: duration-aware monotonic word lift and landing, coordinated chromatic rendering, asynchronous diagnostic output, optional Gaming Mode and adaptive rendering with separate decorative updates, checked application-data backup before update, manual backup and non-destructive staged restore, settings last-known-good recovery, configurable persistent cache size and lifetime, safe cache eviction and malformed cue rejection.

Remaining acceptance: compiler warnings, full original-source cleanup, real video-reference comparison, performance and gaming benchmarks, more complete synchronization/provider validation, profile management, multi-monitor validation, remaining UI and audio improvements, full 30-song and 60-minute live music tests, signed release packaging and upgrade/installation acceptance. No production publication or installation performed. Do not represent this candidate as complete or as an official 3.0 release.
