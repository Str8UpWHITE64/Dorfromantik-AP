#!/usr/bin/env python3
"""Builds the whole release from the last commit: plugin, zip, apworld, release notes and
checksums. The one command for making a release.

    python tools/build_release.py [--game-dir PATH] [--out-dir PATH] [--check-zip ZIP]

1. Refuses to run if the working tree has uncommitted changes.
2. Exports HEAD with git archive into a temp folder, so only committed files are built.
3. Checks that archipelago.json, the csproj and Plugin.cs all carry the same version.
4. Builds the plugin (Release, never deployed into the game folder).
5. Packs the zip and the .apworld.
6. Scans the result: dev files, .cfg/.pdb/.yaml files, local paths, and the exact file
   list (tools/release-files.txt). Any hit stops the build before anything is written.
7. Writes the GitHub release body from CHANGELOG.md and the sha256 sums, and prints the
   publishing steps.

It never tags, pushes or publishes anything. That part is yours.

The repository holds source only. The zip is extract-and-done: BepInEx, the unstripped
corlib and a doorstop_config.ini already pointing at it, because that is the one setting
whose failure mode is a silent crash with no log file at all.

Builds are reproducible: the compiler is deterministic, the repo path is mapped away, and
zip entries are sorted with a fixed timestamp and fixed deflate level. Two machines
building the same commit against the same game files should print the same sha256 sums.

Python 3, standard library only.
"""
import argparse
import hashlib
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import zipfile
from pathlib import Path

# The BepInEx 5 build the zip is made to ship. Change this one line when moving to a newer
# 5.x release (and tools/release-files.txt if its file list changed).
EXPECTED_BEPINEX_VERSION = "5.4.23.5"

# Every zip entry gets this timestamp, so the zip does not depend on when it was built.
FIXED_TIME = (2000, 1, 1, 0, 0, 0)
DEFLATE_LEVEL = 6

REPO = Path(__file__).resolve().parent.parent
MANIFEST = Path(__file__).resolve().parent / "release-files.txt"

REQUIRED_LICENSES = [
    "LGPL-2.1.txt",  # covers BepInEx and Doorstop, both LGPL-2.1
    "Mono-MIT.txt",
    "Archipelago.MultiClient.Net-MIT.txt",
    "Newtonsoft.Json-MIT.txt",
    "websocket-sharp-MIT.txt",
]

# Anything with these in its path is a dev tool, not part of the mod.
DEV_NAME = re.compile(r"harness|devctl", re.I)
DEV_EXTENSIONS = {".cfg", ".pdb", ".yaml", ".yml"}

# websocket-sharp.dll carries its upstream author's PDB path. It has shipped like that since
# 0.1.0 and is not ours, so the generic "a Windows user-profile path" rule is waived for
# that one file and that one string, nothing else.
UPSTREAM_PATH_EXCEPTIONS = {
    "BepInEx/plugins/DorfromantikAP/websocket-sharp.dll": "C:\\Users\\Ijwu\\",
}
USER_PATH = re.compile(rb"[A-Za-z]:\\Users\\[A-Za-z0-9_. -]{1,32}\\")


class BuildError(Exception):
    def __init__(self, problems):
        self.problems = [problems] if isinstance(problems, str) else list(problems)


# --- zip helpers -----------------------------------------------------------------------

def write_zip(zip_path, root, prefix="", skip=None):
    """Entries are sorted, with forward-slash names, a fixed timestamp, fixed attributes and
    a fixed deflate level, so the bytes depend only on the file contents."""
    root = Path(root)
    items = {}
    for f in root.rglob("*"):
        if f.is_file():
            name = prefix + f.relative_to(root).as_posix()
            if skip and skip(name):
                continue
            items[name] = f
    if zip_path.exists():
        zip_path.unlink()
    with zipfile.ZipFile(zip_path, "w", zipfile.ZIP_DEFLATED, compresslevel=DEFLATE_LEVEL) as z:
        for name in sorted(items):  # ordinal order
            info = zipfile.ZipInfo(name, FIXED_TIME)
            info.compress_type = zipfile.ZIP_DEFLATED
            info.create_system = 0
            info.external_attr = 0
            with z.open(info, "w") as out:
                out.write(items[name].read_bytes())
        # Python fills in 0600 permissions when it writes an entry; the central directory is
        # written on close, so reset them here to keep the attributes at zero.
        for info in z.infolist():
            info.external_attr = 0


# --- zip scan --------------------------------------------------------------------------

def local_path_patterns(repo_path, game_dir):
    """This machine's own paths, worked out at run time, must not appear inside any shipped
    file (as plain text or UTF-16). On top of that, the generic rule flags any Windows
    user-profile path, which needs no names at all."""
    candidates = []
    user = os.environ.get("USERNAME") or os.environ.get("USER") or ""
    if len(user) >= 4:
        candidates.append(user)
    candidates.append(os.environ.get("USERPROFILE") or str(Path.home()))
    candidates.append(str(repo_path))
    candidates.append(str(Path(repo_path).parent))
    candidates.append(tempfile.gettempdir())
    if game_dir:
        candidates.append(str(game_dir))
    found = set()
    for c in candidates:
        t = c.rstrip("\\/")
        if len(t) < 4:
            continue
        found.update((t, t.replace("\\", "/"), t.replace("/", "\\")))
    return sorted(found)


def scan_zip(zip_path, patterns):
    problems = []
    with zipfile.ZipFile(zip_path) as z:
        entries = [i for i in z.infolist() if not i.filename.endswith("/")]
        names = [i.filename for i in entries]

        for n in names:
            if "\\" in n:
                problems.append(f"Backslash in zip entry name: {n}")
            if DEV_NAME.search(n):
                problems.append(f"Dev file in zip: {n}")
            ext = os.path.splitext(n)[1].lower()
            if ext in DEV_EXTENSIONS:
                problems.append(f"Forbidden {ext} file in zip: {n}")

        if MANIFEST.exists():
            expected = [l.strip() for l in MANIFEST.read_text(encoding="utf-8").splitlines()
                        if l.strip() and not l.startswith("#")]
            for n in expected:
                if n not in names:
                    problems.append(f"Expected file missing from zip: {n}")
            for n in names:
                if n not in expected:
                    problems.append(f"Unexpected file in zip: {n} (add it to tools/release-files.txt if intended)")
        else:
            problems.append(f"No file list at '{MANIFEST}'.")

        compiled = []
        for p in patterns:
            compiled.append((p, re.compile(re.escape(p.encode("latin-1", "replace")), re.I)))
            compiled.append((p, re.compile(re.escape(p.encode("utf-16-le")), re.I)))

        for info in entries:
            data = z.read(info.filename)
            waived = UPSTREAM_PATH_EXCEPTIONS.get(info.filename)
            for m in sorted({m.group(0) for m in USER_PATH.finditer(data)}):
                text = m.decode("latin-1")
                if waived and text.startswith(waived):
                    continue
                problems.append(f"Local user path in {info.filename}: {text}")
            hit = set()
            for p, rx in compiled:
                if p not in hit and rx.search(data):
                    hit.add(p)
                    problems.append(f"Local path '{p}' found inside {info.filename}")
    return problems


def scan_apworld(ap_path):
    problems = []
    with zipfile.ZipFile(ap_path) as z:
        names = z.namelist()
    for n in names:
        if re.search(r"harness|devctl|\.pyc$|\.yaml$", n, re.I):
            problems.append(f"Unexpected file in apworld: {n}")
    if "dorfromantik/archipelago.json" not in names:
        problems.append("dorfromantik/archipelago.json is missing from the apworld.")
    return problems


# --- helpers ---------------------------------------------------------------------------

def run_git(*args):
    r = subprocess.run(["git", "-C", str(REPO), *args], capture_output=True)
    if r.returncode != 0:
        raise BuildError(f"git {' '.join(args)} failed: {r.stderr.decode(errors='replace').strip()}")
    return r.stdout.decode("utf-8", errors="replace")


def file_version(path):
    """The FileVersion string of a Windows DLL, as Explorer shows it (stdlib ctypes only)."""
    if sys.platform != "win32":
        return None
    import ctypes
    from ctypes import wintypes
    ver = ctypes.WinDLL("version", use_last_error=True)
    ver.GetFileVersionInfoSizeW.argtypes = [wintypes.LPCWSTR, ctypes.POINTER(wintypes.DWORD)]
    ver.GetFileVersionInfoW.argtypes = [wintypes.LPCWSTR, wintypes.DWORD, wintypes.DWORD, ctypes.c_void_p]
    ver.VerQueryValueW.argtypes = [ctypes.c_void_p, wintypes.LPCWSTR,
                                   ctypes.POINTER(ctypes.c_void_p), ctypes.POINTER(wintypes.UINT)]
    size = ver.GetFileVersionInfoSizeW(str(path), None)
    if not size:
        return None
    buf = ctypes.create_string_buffer(size)
    if not ver.GetFileVersionInfoW(str(path), 0, size, buf):
        return None
    ptr, length = ctypes.c_void_p(), wintypes.UINT()
    langs = []
    if ver.VerQueryValueW(buf, "\\VarFileInfo\\Translation", ctypes.byref(ptr), ctypes.byref(length)):
        raw = ctypes.string_at(ptr.value, length.value)
        for i in range(0, len(raw) - 3, 4):
            lang = int.from_bytes(raw[i:i + 2], "little")
            cp = int.from_bytes(raw[i + 2:i + 4], "little")
            langs.append(f"{lang:04x}{cp:04x}")
    for lc in langs + ["040904b0", "040904e4"]:
        if ver.VerQueryValueW(buf, f"\\StringFileInfo\\{lc}\\FileVersion", ctypes.byref(ptr), ctypes.byref(length)):
            return ctypes.wstring_at(ptr.value, length.value).rstrip("\x00")
    return None


README_INSTALL = r"""Dorfromantik Archipelago v@VERSION@
==================================

INSTALL
  Extract everything in this zip into your Dorfromantik folder, next to
  Dorfromantik.exe. Overwrite if asked. That is the whole install - BepInEx and the
  corlib fix are already configured.

  Steam: right-click Dorfromantik > Manage > Browse local files.

CONNECT
  Start the game. A connection window opens over the main menu. Type your server
  (host and port), your slot name exactly as it appears in your YAML, and the password
  if the room has one, then press Connect. The game only connects when you press
  Connect.

  Once a connection works, what you entered is saved to
  BepInEx\config\DorfromantikAP.cfg, so next time the window is already filled in.
  The Archipelago button at the top middle of the main menu opens and closes the
  window, and Play Vanilla switches the randomizer off for that session.

PLAY
  Start runs from "Your Games > New Game", in Classic mode. Your stack holds exactly
  the tiles Archipelago has given you - when it runs out, the run ends and you start
  another. Completed flags are sent as checks and your totals carry across runs.

  The Resume button is disabled in AP mode. The main menu runs a live game behind
  itself as its backdrop, and that one is dealt before Archipelago answers, so
  resuming it would give you a stand-in deck instead of your real inventory.

  Archipelago runs use their own save folder, so your vanilla saves, rewards and
  challenge progress are never touched.

TROUBLE
  Game will not start, no BepInEx\LogOutput.log appears:
    doorstop_config.ini must contain, under [UnityMono]:
      dll_search_path_override = unstripped_corlib
    Dorfromantik ships a stripped mscorlib and BepInEx cannot load without a full
    one. This zip sets it already, so check the file was not overwritten.

LICENSES
  This mod is MIT (see LICENSE). It bundles BepInEx, Unity Doorstop and the Mono
  class libraries - see THIRD_PARTY_NOTICES.md and the licenses\ folder."""


def sha256(path):
    return hashlib.sha256(Path(path).read_bytes()).hexdigest()


def default_game_dir():
    env = os.environ.get("DORFROMANTIK_DIR")
    if env:
        return Path(env)
    pf = os.environ.get("ProgramFiles(x86)") or r"C:\Program Files (x86)"
    return Path(pf) / "Steam" / "steamapps" / "common" / "Dorfromantik"


# --- the build -------------------------------------------------------------------------

def build(game_dir, out_dir):
    # 1. committed files only
    dirty = [l for l in run_git("status", "--porcelain").splitlines() if l.strip()]
    if dirty:
        print("Uncommitted changes:")
        for l in dirty:
            print(f"    {l}")
        raise BuildError("The working tree has uncommitted changes. A release is built from "
                         "the last commit only; commit or stash first.")
    commit = run_git("rev-parse", "HEAD").strip()
    branch = run_git("rev-parse", "--abbrev-ref", "HEAD").strip()

    work = Path(tempfile.gettempdir()) / "dorfap-release-work"
    if work.exists():
        shutil.rmtree(work)
    src = work / "src"
    src.mkdir(parents=True)
    export = work / "export.zip"
    run_git("archive", "--format=zip", "-o", str(export), "HEAD")
    with zipfile.ZipFile(export) as z:
        z.extractall(src)

    # 2. versions
    def read(rel):
        return (src / rel).read_text(encoding="utf-8-sig")

    ap_version = json.loads(read("apworld/dorfromantik/archipelago.json")).get("world_version")
    m = re.search(r"<Version>([^<]+)</Version>", read("mod/DorfromantikAP/DorfromantikAP.csproj"))
    csproj_version = m.group(1) if m else None
    m = re.search(r'PluginVersion\s*=\s*"([^"]+)"', read("mod/DorfromantikAP/Plugin.cs"))
    plugin_version = m.group(1) if m else None
    if not ap_version or ap_version != csproj_version or ap_version != plugin_version:
        raise BuildError([
            "The version differs between files; make all three the same and commit:",
            f"  archipelago.json world_version = '{ap_version}'",
            f"  DorfromantikAP.csproj <Version> = '{csproj_version}'",
            f"  Plugin.cs PluginVersion         = '{plugin_version}'"])
    version = ap_version
    print(f"Building release v{version} from commit {commit[:7]} ({branch})")

    out_dir = Path(out_dir) if out_dir else REPO / "release" / version
    out_dir = out_dir.resolve()

    # 3. changelog
    m = re.search(r"^##[ \t]+" + re.escape(version) + r"[ \t]*\r?\n(.*?)(?=^##\s|\Z)",
                  read("CHANGELOG.md"), re.S | re.M)
    section = m.group(1).strip() if m else ""

    # 4. preflight
    problems = []
    if not section:
        problems.append(f"CHANGELOG.md has no '## {version}' section (or it is empty).")
    licenses = src / "licenses"
    for name in REQUIRED_LICENSES:
        if not (licenses / name).exists():
            problems.append(f"Missing licenses/{name} - see licenses/README.md.")

    sources = {
        "winhttp.dll": game_dir / "winhttp.dll",
        "doorstop_config.ini": game_dir / "doorstop_config.ini",
        ".doorstop_version": game_dir / ".doorstop_version",
        "unstripped_corlib": game_dir / "unstripped_corlib",
        "BepInEx core": game_dir / "BepInEx" / "core",
    }
    for key, path in sources.items():
        if not path.exists():
            problems.append(f"Missing {key} at '{path}'. Pass --game-dir or set DORFROMANTIK_DIR.")

    # The BepInEx being packed must be the expected 5.x build, not whatever the folder holds.
    bepinex_dll = game_dir / "BepInEx" / "core" / "BepInEx.dll"
    bepinex_version = None
    if bepinex_dll.exists():
        bepinex_version = file_version(bepinex_dll)
        if bepinex_version != EXPECTED_BEPINEX_VERSION:
            problems.append(
                f"BepInEx in '{game_dir}' is version '{bepinex_version}', but this release packs "
                f"BepInEx {EXPECTED_BEPINEX_VERSION}. Install that version there, or change "
                f"EXPECTED_BEPINEX_VERSION at the top of this script.")

    # The whole point of the bundle. Shipping a config without this produces a game that
    # crashes on launch writing no log, which reads as "the mod is broken".
    ini = sources["doorstop_config.ini"]
    if ini.exists():
        if not re.search(r"dll_search_path_override\s*=\s*unstripped_corlib",
                         ini.read_text(encoding="utf-8-sig", errors="replace")):
            problems.append("doorstop_config.ini does not set dll_search_path_override = "
                            f"unstripped_corlib. Fix it in '{game_dir}' before packaging.")
    if problems:
        raise BuildError(problems)

    # 5. build. Forward slashes in GameDir: backslash paths get mangled when MSBuild is
    # started from some shells. SkipDeploy keeps the build from writing into the game folder.
    print("Building the plugin...", flush=True)
    game_arg = str(game_dir).replace("\\", "/").rstrip("/")
    r = subprocess.run(["dotnet", "build", str(src / "mod" / "DorfromantikAP" / "DorfromantikAP.csproj"),
                        "-c", "Release", f"-p:GameDir={game_arg}", "-p:SkipDeploy=true",
                        "-nologo", "-v:minimal"])
    if r.returncode != 0:
        raise BuildError(f"dotnet build failed (exit code {r.returncode}).")
    plugin_bin = src / "mod" / "DorfromantikAP" / "bin" / "Release"
    if not (plugin_bin / "DorfromantikAP.dll").exists():
        raise BuildError(f"The build did not produce DorfromantikAP.dll in '{plugin_bin}'.")

    # 6. stage
    stage = work / "stage"
    stage.mkdir()
    for f in ("winhttp.dll", "doorstop_config.ini", ".doorstop_version"):
        shutil.copy(sources[f], stage)
    shutil.copytree(sources["unstripped_corlib"], stage / "unstripped_corlib")
    shutil.copytree(sources["BepInEx core"], stage / "BepInEx" / "core")
    print(f"Packed BepInEx {bepinex_version}")

    # The plugin comes from bin/Release, never from the installed plugins folder - the
    # diagnostics write their dumps into that folder, and those are the game's data, not ours.
    plugin_out = stage / "BepInEx" / "plugins" / "DorfromantikAP"
    plugin_out.mkdir(parents=True)
    for dll in sorted(plugin_bin.glob("*.dll")):
        shutil.copy(dll, plugin_out)

    shutil.copy(src / "LICENSE", stage)
    shutil.copy(src / "THIRD_PARTY_NOTICES.md", stage)
    (stage / "licenses").mkdir()
    for f in sorted(licenses.glob("*.txt")):
        shutil.copy(f, stage / "licenses")

    # UTF-8 with a BOM and fixed CRLF endings, so the file does not depend on the platform.
    text = README_INSTALL.replace("@VERSION@", version).replace("\r\n", "\n").replace("\n", "\r\n") + "\r\n"
    (stage / "README-INSTALL.txt").write_bytes(b"\xef\xbb\xbf" + text.encode("utf-8"))

    # 7. zip and apworld, built in the work folder; nothing reaches out_dir until the scan passes
    zip_name = f"Dorfromantik-AP-v{version}.zip"
    ap_name = "dorfromantik.apworld"
    zip_tmp = work / zip_name
    ap_tmp = work / ap_name
    write_zip(zip_tmp, stage)
    # An .apworld is the world package zipped with its folder name as the root entry.
    # __pycache__ is build output and test/ is not needed by a player's install.
    write_zip(ap_tmp, src / "apworld" / "dorfromantik", "dorfromantik/",
              lambda n: re.search(r"(^|/)(__pycache__|test)/", n) is not None)

    # 8. scan
    print("Scanning the zip...")
    scan = scan_zip(zip_tmp, local_path_patterns(REPO, game_dir)) + scan_apworld(ap_tmp)
    if scan:
        raise BuildError(scan)

    # 9. outputs
    out_dir.mkdir(parents=True, exist_ok=True)
    zip_out = out_dir / zip_name
    ap_out = out_dir / ap_name
    shutil.copyfile(zip_tmp, zip_out)
    shutil.copyfile(ap_tmp, ap_out)

    notes_name = f"release-notes-{version}.md"
    notes = (f"## Dorfromantik Archipelago {version}\n\n"
             f"**Install:** extract `{zip_name}` into your Dorfromantik folder and install "
             f"`{ap_name}`. Mod and apworld must both be {version}.\n\n"
             f"{section.replace(chr(13) + chr(10), chr(10))}\n")
    (out_dir / notes_name).write_bytes(notes.encode("utf-8"))

    sums = [f"{sha256(f)}  {f.name}" for f in (zip_out, ap_out)]
    (out_dir / "SHA256SUMS.txt").write_bytes(("\n".join(sums) + "\n").encode("utf-8"))

    shutil.rmtree(work, ignore_errors=True)

    with zipfile.ZipFile(zip_out) as z:
        file_count = len(z.namelist())
    print()
    print(f"Release v{version} built from {commit[:7]} - scan passed, {file_count} files in the zip.")
    print(f"Output: {out_dir}")
    for f in sorted(out_dir.iterdir()):
        if f.is_file():
            print(f"  {f.name}  ({f.stat().st_size:,} bytes)")
    print()
    print("sha256 (compare with another machine building the same commit):")
    for s in sums:
        print(f"  {s}")
    print()
    print(f"Nothing has been tagged, pushed or published. To publish v{version}, run:")
    push_branch = branch if branch != "HEAD" else "<your branch>"
    print(f"  git tag v{version} {commit}")
    print(f"  git push origin {push_branch} v{version}")
    print(f'  gh release create v{version} "{zip_out}" "{ap_out}" '
          f'--title "Dorfromantik Archipelago {version}" --notes-file "{out_dir / notes_name}"')


def main():
    ap = argparse.ArgumentParser(description="Build, check and package the release from the last commit.")
    ap.add_argument("--game-dir", help="Dorfromantik install with BepInEx; only read, never written "
                    "(default: DORFROMANTIK_DIR, else the standard Steam folder)")
    ap.add_argument("--out-dir", help="default: release/<version> in the repository (gitignored)")
    ap.add_argument("--check-zip", help="only run the zip scan on an existing zip, then exit")
    args = ap.parse_args()
    game_dir = Path(args.game_dir) if args.game_dir else default_game_dir()
    try:
        if args.check_zip:
            problems = scan_zip(Path(args.check_zip), local_path_patterns(REPO, game_dir))
            if problems:
                raise BuildError(problems)
            print("Zip scan passed.")
            return 0
        build(game_dir, args.out_dir)
        return 0
    except BuildError as e:
        print("\nRelease build stopped:")
        for p in e.problems:
            print(f"  - {p}")
        return 1


if __name__ == "__main__":
    sys.exit(main())
