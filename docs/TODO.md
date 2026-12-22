# TODO

## Before 5.10.1

- [ ] Release note: 5.10.0 users must delete these leftovers from `UserLibs` (extracting the new zip does not remove them, and they cause the ADOFAI startup error)
  - `System.Collections.Concurrent.dll`
  - `System.Diagnostics.DiagnosticSource.dll`
  - `System.IO.FileSystem.Primitives.dll`
  - `System.Linq.dll`
  - `System.Runtime.Numerics.dll`
  - `System.Security.Cryptography.OpenSsl.dll`
  - `System.Security.Cryptography.Primitives.dll`
  - `System.Text.RegularExpressions.dll`
  - `System.Threading.dll`
- [ ] Release note: KeyViewer is built in, so `Overlayer.Module.KeyViewer.dll` can be deleted (module 1.0.1 does not load on 5.10.0)
- [ ] Test on Windows, an old Unity (2020.3) game, and an IL2CPP game

## Fixes

- [ ] Letter spacing is randomly dropped between some characters with the bundled fonts: Unity leaves `featureLookupFlags` uninitialized in the dynamic font's kerning pairs, so TMP may read "ignore spacing". Clear the flags after the pairs load

## Small optimizations

- [ ] Non-string Fx: do not compile the text template, since evaluation never uses it

## Low priority

- [ ] `netstandard.dll` load error in the MelonLoader log (harmless in ADOFAI; old games may need the file)

## Much later

- [ ] Zig native: build in `release.yml`, pass all tests with it enabled (47 are skipped without it), test loading on each OS
- [ ] Evaluate bool Fx natively (needs Zig native)
- [ ] v6 concept idea (may be dropped): a creative tool over the game instead of a web-like settings window. HUD editor first, thin edge panels, dense rows, live values next to tags
