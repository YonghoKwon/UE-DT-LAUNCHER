#!/usr/bin/env python3
"""Mock tests for scripts/publish-company-release.ps1 GitHub list propagation retries."""

import argparse
from importlib import import_module
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import textwrap
import time

from ci_text import configure_console


configure_console()
REPO = Path(__file__).resolve().parent.parent
guide = import_module("render-company-rollout")
checksums = import_module("write-release-checksums")
candidate_tool = import_module("company-release-candidate")
rollout_test = import_module("test-company-rollout-guide")

VERSION = "1.2.3"
TAG = "v1.2.3-test"
REPOSITORY = "example-org/ue-dt-launcher"


FAKE_GH_SCRIPT = textwrap.dedent(
    """\
    import json
    import os
    from pathlib import Path
    import shutil
    import sys

    state_path = Path(os.environ["MOCK_GH_STATE"])
    state = json.loads(state_path.read_text(encoding="utf-8"))
    args = sys.argv[1:]
    state["calls"].append(args)

    def save():
        state_path.write_text(json.dumps(state, ensure_ascii=False), encoding="utf-8")

    def fail(msg):
        save()
        sys.stderr.write(msg + "\\n")
        sys.exit(1)

    if len(args) >= 2 and args[0] == "api":
        # Find endpoint (first non-flag arg after api / --hostname / --method / -f / --jq)
        method = "GET"
        endpoint = ""
        jq_expr = ""
        i = 1
        while i < len(args):
            if args[i] in ("--hostname", "--method", "-f", "--jq"):
                if args[i] == "--method":
                    method = args[i + 1]
                elif args[i] == "--jq":
                    jq_expr = args[i + 1]
                i += 2
            elif args[i] == "--paginate":
                i += 1
            else:
                endpoint = args[i]
                i += 1

        if method == "POST" and endpoint.endswith("/git/refs"):
            state["tag_created"] = True
            save()
            print("{}")
            sys.exit(0)

        if "/git/matching-refs/tags/" in endpoint:
            if state.get("tag_created"):
                out = [{"ref": "refs/tags/" + state["tag"], "object": {"type": "commit", "sha": state["commit"]}}]
            else:
                out = []
            save()
            print(json.dumps(out))
            sys.exit(0)

        if endpoint.endswith("/releases?per_page=100"):
            phase = state["phase"]
            if phase == "initial":
                releases = []
            elif phase == "after_create":
                state["after_create_list_calls"] += 1
                idx = state["after_create_list_calls"]
                mode = state["mode"]
                if mode == "two_empty_then_ok" and idx <= 2:
                    releases = []
                elif mode == "always_empty":
                    releases = []
                elif mode == "duplicate_tag":
                    releases = [state["release"], dict(state["release"], id=99)]
                elif mode == "wrong_release":
                    bad = dict(state["release"], body="Notes\\n\\nApproved candidate.json SHA-256: " + ("0" * 64) + "\\n")
                    releases = [bad]
                else:
                    releases = [state["release"]]
            elif phase == "after_upload":
                state["after_upload_list_calls"] += 1
                idx = state["after_upload_list_calls"]
                if state["mode"] == "upload_lag" and idx <= 2:
                    releases = []
                else:
                    releases = [state["release"]]
            else:
                releases = [state["release"]]
            save()
            if jq_expr == ".[] | @json":
                for item in releases:
                    print(json.dumps(item))
            else:
                print(json.dumps(releases))
            sys.exit(0)

        if "/assets?per_page=100" in endpoint:
            assets = state["assets"]
            if state["phase"] == "after_upload":
                state["after_upload_asset_calls"] += 1
                if state["mode"] == "upload_lag":
                    assets = [{key: value for key, value in asset.items() if key != "digest"} for asset in assets]
                    if state["after_upload_asset_calls"] <= 2:
                        assets = assets[:-1]
                if state["mode"] in ("wrong_size", "wrong_digest") and state["after_upload_asset_calls"] == 1:
                    wrong = dict(assets[0])
                    if state["mode"] == "wrong_size":
                        wrong["size"] += 1
                    else:
                        wrong["digest"] = "sha256:" + ("0" * 64)
                    assets = [wrong]
            save()
            if jq_expr == ".[] | @json":
                for item in assets:
                    print(json.dumps(item))
            else:
                print(json.dumps(assets))
            sys.exit(0)

        fail("Unexpected api endpoint: " + endpoint)

    if len(args) >= 2 and args[0] == "release":
        sub = args[1]
        if sub == "create":
            state["release"]["body"] = Path(args[args.index("--notes-file") + 1]).read_text(encoding="utf-8")
            state["create_count"] += 1
            state["phase"] = "after_create"
            save()
            print("https://github.com/" + state["repository"] + "/releases/tag/" + state["tag"])
            sys.exit(0)
        if sub == "upload":
            state["upload_count"] += 1
            state["phase"] = "after_upload"
            public_dir = Path(state["public_dir"])
            uploaded = []
            for idx, name in enumerate(sorted(p.name for p in public_dir.iterdir()), start=100):
                p = public_dir / name
                uploaded.append({
                    "id": idx,
                    "name": name,
                    "size": p.stat().st_size,
                    "digest": "sha256:" + state["hashes"][name],
                    "state": "uploaded",
                })
            state["assets"] = uploaded
            save()
            sys.exit(0)
        if sub == "download":
            dest = Path(args[args.index("--dir") + 1])
            dest.mkdir(parents=True, exist_ok=True)
            public_dir = Path(state["public_dir"])
            for item in public_dir.iterdir():
                shutil.copy2(item, dest / item.name)
            save()
            sys.exit(0)
        if sub == "edit":
            state["edit_count"] += 1
            save()
            sys.exit(0)

    fail("Unexpected gh invocation: " + repr(args))
    """
)


def build_candidate(base: Path, commit: str, public_only: bool = False):
    root = base / ("candidate-public-only" if public_only else "candidate")
    public = root / "public"
    public.mkdir(parents=True)
    rollout_test.COMMIT = commit
    rollout_test.fixture(public, VERSION, short_update=True)
    subprocess.run(
        [
            sys.executable,
            guide.__file__,
            str(public),
            VERSION,
            commit,
            "--tag",
            TAG,
            "--public-output",
            str(public),
        ],
        check=True,
    )
    checksums.write_manifest(public)
    if not public_only:
        private = root / "private"
        private.mkdir(parents=True)
        short = guide.short_rollout_guide
        public_doc = (public / guide.guide_name(VERSION)).read_text(encoding="utf-8")
        values = {name: item[1] for name, item in short.company_value_fields(VERSION).items()}
        (private / guide.guide_name(VERSION, private=True)).write_text(
            short.render_company(public_doc, values), encoding="utf-8", newline="\n")
    (root / "environment.json").write_text(json.dumps({"sourceCommit": commit}), encoding="utf-8")
    approved_sha = candidate_tool.record_candidate(root, VERSION, commit, public_only=public_only)
    names = candidate_tool.verify(root, approved_sha)
    hashes = {name: checksums.digest(public / name) for name in names}
    return root, approved_sha, hashes


def install_fake_gh(bin_dir: Path):
    bin_dir.mkdir(parents=True, exist_ok=True)
    py_script = bin_dir / "fake_gh.py"
    py_script.write_text(FAKE_GH_SCRIPT, encoding="utf-8", newline="\n")
    if os.name == "nt":
        shim = bin_dir / "gh.cmd"
        shim.write_text(
            f'@echo off\r\n"{sys.executable}" "{py_script}" %*\r\n',
            encoding="utf-8",
        )
    else:
        shim = bin_dir / "gh"
        shim.write_text(
            f'#!/bin/sh\nexec "{sys.executable}" "{py_script}" "$@"\n',
            encoding="utf-8",
            newline="\n",
        )
        shim.chmod(0o755)


def run_case(pwsh: str, base: Path, candidate: Path, commit: str, approved_sha: str, hashes: dict, mode: str, stage: str = "Draft"):
    case_dir = base / f"case-{mode}-{stage.lower()}"
    case_dir.mkdir(parents=True)
    notes = case_dir / "notes.md"
    notes_body = "Synthetic release notes.\n"
    if mode in {"private_notes", "filled_notes"}:
        notes_body = (candidate / "private" / guide.guide_name(VERSION, private=True)).read_text(encoding="utf-8")
        if mode == "filled_notes":
            notes_body = notes_body.replace(guide.short_rollout_guide.PRIVATE_NOTICE, "")
    notes.write_text(notes_body, encoding="utf-8", newline="\n")
    download = case_dir / "download"
    state_path = case_dir / "state.json"
    release_body = f"Synthetic release notes.\n\nApproved candidate.json SHA-256: {approved_sha}\n"
    state = {
        "mode": mode,
        "phase": "existing" if mode == "body_changed" else "initial",
        "tag": TAG,
        "commit": commit,
        "repository": REPOSITORY,
        "public_dir": str(candidate / "public"),
        "hashes": hashes,
        "tag_created": mode == "body_changed",
        "create_count": 0,
        "upload_count": 0,
        "edit_count": 0,
        "after_create_list_calls": 0,
        "after_upload_list_calls": 0,
        "after_upload_asset_calls": 0,
        "assets": [],
        "release": {
            "id": 42,
            "tag_name": TAG,
            "draft": True,
            "prerelease": True,
            "body": release_body,
        },
        "calls": [],
    }
    state_path.write_text(json.dumps(state, ensure_ascii=False), encoding="utf-8")

    env = os.environ.copy()
    env["PATH"] = str(base / "bin") + os.pathsep + env.get("PATH", "")
    env["MOCK_GH_STATE"] = str(state_path)

    script = REPO / "scripts" / "publish-company-release.ps1"
    cmd = [
        pwsh,
        "-NoProfile",
        "-NonInteractive",
        "-File",
        str(script),
        "-Stage",
        stage,
        "-Repository",
        REPOSITORY,
        "-Candidate",
        str(candidate),
        "-Version",
        VERSION,
        "-Tag",
        TAG,
        "-ApprovedCommit",
        commit,
        "-ApprovedCandidateSha256",
        approved_sha,
        "-ReleaseTitle",
        f"Test {VERSION}",
        "-ReleaseNotes",
        str(notes),
        "-Download",
        str(download),
    ]
    start = time.monotonic()
    result = subprocess.run(cmd, env=env, capture_output=True, text=True, encoding="utf-8", errors="replace")
    elapsed = time.monotonic() - start
    final_state = json.loads(state_path.read_text(encoding="utf-8"))
    return result, elapsed, final_state


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--pwsh", default=shutil.which("pwsh"))
    args = parser.parse_args()
    if not args.pwsh:
        sys.stderr.write("pwsh 7.4+ is required to run test-publish-company-release.py\n")
        return 2

    commit = subprocess.check_output(["git", "-C", str(REPO), "rev-parse", "HEAD"], text=True).strip()
    with tempfile.TemporaryDirectory(prefix="uedt-pub-test-") as tmp:
        # Windows runners can supply an 8.3 TEMP path, but the release inventory requires canonical paths.
        base = Path(tmp).resolve(strict=True)
        install_fake_gh(base / "bin")
        candidate, approved_sha, hashes = build_candidate(base, commit)

        # 1. Two empty lists after draft create, then success
        res, elapsed, st = run_case(args.pwsh, base, candidate, commit, approved_sha, hashes, "two_empty_then_ok")
        assert res.returncode == 0, f"two_empty_then_ok failed ({res.returncode}):\nSTDOUT:\n{res.stdout}\nSTDERR:\n{res.stderr}"
        assert f"OK Draft {TAG} {approved_sha}" in res.stdout, res.stdout
        assert st["create_count"] == 1, st
        assert st["upload_count"] == 1, st
        assert st["edit_count"] == 0, st
        assert st["after_create_list_calls"] == 4, st
        assert f"https://github.com/{REPOSITORY}/blob/{commit}/tools/Convert-CompanyRollout.ps1" in st["release"]["body"]
        print(f"PASS two_empty_then_ok ({elapsed:.1f}s, list_calls={st['after_create_list_calls']})")

        # 2. Upload lag: two partial asset lists + two empty release lists after upload, then success
        res, elapsed, st = run_case(args.pwsh, base, candidate, commit, approved_sha, hashes, "upload_lag")
        assert res.returncode == 0, f"upload_lag failed ({res.returncode}):\nSTDOUT:\n{res.stdout}\nSTDERR:\n{res.stderr}"
        assert st["create_count"] == 1, st
        assert st["upload_count"] == 1, st
        assert st["edit_count"] == 0, st
        assert st["after_upload_asset_calls"] >= 3, st
        assert st["after_upload_list_calls"] >= 3, st
        print(f"PASS upload_lag ({elapsed:.1f}s, asset_calls={st['after_upload_asset_calls']}, release_calls={st['after_upload_list_calls']})")

        # 3. Duplicate tag fails immediately without retry
        res, elapsed, st = run_case(args.pwsh, base, candidate, commit, approved_sha, hashes, "duplicate_tag")
        combined = res.stdout + "\n" + res.stderr
        assert res.returncode != 0, "duplicate_tag unexpectedly succeeded"
        assert "여럿" in combined, combined
        assert st["create_count"] == 1, st
        assert st["upload_count"] == 0, st
        assert st["after_create_list_calls"] == 1, st
        print(f"PASS duplicate_tag ({elapsed:.1f}s, list_calls={st['after_create_list_calls']})")

        # 4. Wrong release content fails immediately without retry
        res, elapsed, st = run_case(args.pwsh, base, candidate, commit, approved_sha, hashes, "wrong_release")
        combined = res.stdout + "\n" + res.stderr
        assert res.returncode != 0, "wrong_release unexpectedly succeeded"
        assert "다릅니다" in combined, combined
        assert st["create_count"] == 1, st
        assert st["upload_count"] == 0, st
        assert st["after_create_list_calls"] == 1, st
        print(f"PASS wrong_release ({elapsed:.1f}s, list_calls={st['after_create_list_calls']})")

        # 5. Always empty after create -> retries up to 30s, then fails with actionable guidance
        res, elapsed, st = run_case(args.pwsh, base, candidate, commit, approved_sha, hashes, "always_empty")
        combined = res.stdout + "\n" + res.stderr
        assert res.returncode != 0, "always_empty unexpectedly succeeded"
        assert elapsed >= 28.0, f"always_empty gave up too early: {elapsed:.1f}s"
        assert st["create_count"] == 1, st
        assert st["upload_count"] == 0, st
        assert st["after_create_list_calls"] >= 3, st
        assert "GitHub" in combined and "확인" in combined, combined
        print(f"PASS always_empty ({elapsed:.1f}s, list_calls={st['after_create_list_calls']})")

        for mode, mismatch in (("wrong_size", "크기"), ("wrong_digest", "SHA-256")):
            res, elapsed, st = run_case(args.pwsh, base, candidate, commit, approved_sha, hashes, mode)
            combined = res.stdout + "\n" + res.stderr
            assert res.returncode != 0, f"{mode} unexpectedly succeeded"
            assert st["after_upload_asset_calls"] == 1, st
            assert st["calls"][-1][0] == "api" and "/assets?per_page=100" in " ".join(st["calls"][-1]), st
            assert (st["create_count"], st["upload_count"], st["edit_count"]) == (1, 1, 0), st
            assert st["assets"][0]["name"] in combined and mismatch in combined, combined
            print(f"PASS {mode} ({elapsed:.1f}s, asset_calls=1, no further calls)")

        for mode, diagnostic in (("private_notes", "회사용 가이드"), ("filled_notes", "회사 값이 있는 가이드"),
                                 ("body_changed", "본문 또는 변환 도구 링크")):
            res, _, st = run_case(args.pwsh, base, candidate, commit, approved_sha, hashes, mode)
            assert res.returncode != 0 and diagnostic in res.stderr, res
            assert (st["create_count"], st["upload_count"], st["edit_count"]) == (0, 0, 0), st
            if mode != "body_changed":
                assert not st["calls"], st
        extra = candidate / "public" / guide.guide_name(VERSION, private=True)
        shutil.copyfile(candidate / "private" / extra.name, extra)
        res, _, st = run_case(args.pwsh, base, candidate, commit, approved_sha, hashes, "private_asset")
        assert res.returncode != 0 and not st["calls"], (res, st)

        # Public-only candidate (no private directory) passes Verify and Draft end-to-end
        pub_candidate, pub_sha, pub_hashes = build_candidate(base, commit, public_only=True)
        res, elapsed, st = run_case(args.pwsh, base, pub_candidate, commit, pub_sha, pub_hashes, "public_only", stage="Verify")
        assert res.returncode == 0 and f"OK Verify {TAG} {pub_sha}" in res.stdout, (res.stdout, res.stderr)
        assert not st["calls"], st
        res, elapsed, st = run_case(args.pwsh, base, pub_candidate, commit, pub_sha, pub_hashes, "public_only", stage="Draft")
        assert res.returncode == 0 and f"OK Draft {TAG} {pub_sha}" in res.stdout, (res.stdout, res.stderr)
        assert (st["create_count"], st["upload_count"], st["edit_count"]) == (1, 1, 0), st
        print(f"PASS public_only Verify+Draft ({elapsed:.1f}s)")

    print("PASS: 7 publish retries, 4 private content/body guards, and public-only candidate (1.2.3).")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
