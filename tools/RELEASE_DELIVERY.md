# Offline release delivery and independent verification

Existing update trust identity: RSA-3072 / PSS / SHA-256; SPKI SHA-256
`DCE415E0098125C0172323B25189D8FAB1562CA6461607F4E7A744534FFA8CC7`.
The accompanying PEM is public only. The original private key must never be
uploaded to GitHub or stored with release assets. Recovery, provenance and
owner authorization must be resolved separately before production signing.

1. Complete final acceptance and freeze the exact source commit and artifact
   hashes. Keep only the reviewed release assets in a dedicated staging folder.
2. Use the existing encrypted-key offline feed signer, then
   `Protect-ReleaseDelivery.ps1 -Mode Sign` with the exact source commit, version,
   artifact directory, independently verified public fingerprint and explicit
   owner-local production-signing authorization. Required collateral:
   RELEASE_NOTES.md, THIRD_PARTY_NOTICES.md, sbom.cdx.json. The script signs
   the exact setup and portable bytes as well as the signed feed and packages.
3. On a separate verifier with the independently trusted public PEM, run
   `Protect-ReleaseDelivery.ps1 -Mode Verify` using the expected version, source
   commit and public fingerprint. Transfer only the signed and reviewed assets
   to a GitHub **draft**. Download that draft's assets into a new empty directory
   and repeat the same verification on those bytes before publishing.
4. Publish only after all original mandatory release gates and required
   owner authorization are satisfied. Never execute an unverified setup.
   A detached RSA-PSS signature is not Windows Authenticode, and does not
   remove SmartScreen warnings. A successful verification does not by itself
   establish safe key provenance or source-build equivalence.

The candidate CI runs isolated fixture regressions. Local QA also accepts
an actual isolated Velopack fixture directory. These tests do not sign any
production artifacts. See `tools/Test-ReleaseDelivery.ps1`.
