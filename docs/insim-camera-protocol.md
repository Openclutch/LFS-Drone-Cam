# Verified LFS camera protocol

Source: LFS Manual's current InSim.txt (patch 0.7F; InSim version 9), verified 2026-07-30.

- `IS_CPP` is 32 bytes. With InSim v9 its first `Size` byte is **8**, because v9 defines it as total bytes divided by four.
- Layout: `Size, Type=9, ReqI, Zero, int X/Y/Z, ushort H/P/R, byte ViewPLID, byte InGameCam, float FOV, ushort Time, ushort Flags`; all numeric fields are little-endian.
- Position uses 65,536 units per metre. Heading is unsigned 16-bit: zero points along world +Y; a complete revolution is 65,536 units.
- Send `IS_TINY { Size=1, Type=3, ReqI!=0, SubT=TINY_SCP(6) }` before control. LFS returns `IS_CPP` with that request ID; preserve it to avoid a jump.
- `ISS_SHIFTU=8` enables free view. `ISS_SHIFTU_FOLLOW=32` makes `Pos` relative to `ViewPLID`; without it, `Pos` is absolute. `ISS_VIEW_OVERRIDE=8192` is for in-car orientation/FOV override.
- `Time` is interpolation time in milliseconds. LFS ignores it when changing camera modes.

References: https://en.lfsmanual.net/wiki/InSim.txt (lines 29, 2501-2569, 541-558).
