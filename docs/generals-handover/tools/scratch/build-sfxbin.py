#!/usr/bin/env python3
"""TEST-ONLY engine build for sound evidence, after tools/testbin.py: copies <mirror>/engine/bin and engine/OpenRA.Game into./sfxbin, adds two log lines
to the copied Sound.cs ("Sfx: <name> ok|MISSING" for every effect the engine is asked to play, "Voice: <actor> <definition> clip <name>" for every
unit voice), and builds OpenRA.Game.dll into the copied bin. Nothing is written into the mirror or live."""
import pathlib, shutil, subprocess, sys

HERE = pathlib.Path(__file__).resolve().parent
ENG = pathlib.Path(sys.argv[1]).resolve() / "engine"
TB = pathlib.Path(sys.argv[2]).resolve() if len(sys.argv) > 2 else HERE / "sfxbin"
NOWIN = subprocess.CREATE_NO_WINDOW

SFX_ANCHOR = "\t\t\tif (player != null && player != player.World.LocalPlayer)\n\t\t\t\treturn null;\n\n\t\t\treturn soundEngine.Play2D(sounds[name]"
SFX_LINE = "\t\t\tLog.Write(\"sound\", $\"Sfx: {name} {(sounds[name] == null ? \"MISSING\" : \"ok\")}\"); // TEST BUILD ONLY\n\n"
VOICE_ANCHOR = "\t\t\tif (name == null)\n\t\t\t\treturn false;\n"
VOICE_LINE = ("\t\t\tif (voicedActor != null) // TEST BUILD ONLY\n\t\t\t\tLog.Write(\"sound\", $\"Voice: {voicedActor.Info.Name} {definition} clip {name}\");\n"
              "\t\t\telse // TEST BUILD ONLY\n\t\t\t\tLog.Write(\"sound\", $\"Notify: {type} {definition} clip {name}\");\n\n")


SPOKE_ANCHOR = "\t\t\t\t\treturn soundEngine.Play2D(sounds[name], false, relative, pos, volume, attenuateVolume, category);"
SPOKE_LINE = "\t\t\t\t\tif (voicedActor == null) // TEST BUILD ONLY\n\t\t\t\t\t\tLog.Write(\"sound\", $\"Spoke: {definition} tick {Game.LocalTick} ms {Game.RunTime}\");\n"


def main() -> int:
    if TB.exists():
        shutil.rmtree(TB)
    shutil.copytree(ENG / "bin", TB / "bin")
    shutil.copytree(ENG / "OpenRA.Game", TB / "src" / "engine" / "OpenRA.Game", ignore=shutil.ignore_patterns("bin", "obj"))
    for f in ("Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props", ".editorconfig", "VERSION"):
        if (ENG / f).is_file():
            shutil.copy2(ENG / f, TB / "src" / "engine" / f)
    cs = TB / "src" / "engine" / "OpenRA.Game" / "Sound" / "Sound.cs"
    text = cs.read_bytes().decode("utf-8-sig").replace("\r\n", "\n")
    for anchor in (SFX_ANCHOR, VOICE_ANCHOR, SPOKE_ANCHOR):
        if text.count(anchor) != 1:
            sys.exit("anchor found %d times: %r" % (text.count(anchor), anchor[:60]))
    text = text.replace(SFX_ANCHOR, SFX_LINE + SFX_ANCHOR)
    text = text.replace(SPOKE_ANCHOR, SPOKE_LINE + SPOKE_ANCHOR)
    text = text.replace(VOICE_ANCHOR, VOICE_ANCHOR + "\n" + VOICE_LINE)
    cs.write_bytes(text.encode("utf-8"))
    r = subprocess.run(["dotnet", "build", str(TB / "src" / "engine" / "OpenRA.Game" / "OpenRA.Game.csproj"), "-c", "Release", "--nologo", "-v", "q", "-nodeReuse:false",
                        "-p:TargetPlatform=win-x64", "-o", str(TB / "out")], capture_output=True, text=True, timeout=600, creationflags=NOWIN)
    print(r.stdout[-3000:], r.stderr[-1000:])
    if r.returncode:
        return 1
    shutil.copy2(TB / "out" / "OpenRA.Game.dll", TB / "bin" / "OpenRA.Game.dll")
    print("built", TB / "bin" / "OpenRA.Game.dll")
    return 0


if __name__ == "__main__":
    sys.exit(main())
