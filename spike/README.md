# macOS experiments

Throwaway code that answers questions about macOS before the macOS broker is written. It runs only in
`.github/workflows/spike-macos-broker.yml`, on this branch, and is deleted before the branch is merged. It uses generated
sentinel values and no real key.

- `MacSpike/`: a Native AOT program with a constructor that runs before the .NET runtime. Options switch single protections
  off, so that every "refused" has a run of the same probe that succeeds.
- `native/`: probes written in C.
- `probes/`: one script per group of questions. Each prints lines that start with `RESULT|`.
