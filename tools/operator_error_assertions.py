"""Assertions for the directly copyable operator error block."""

from pathlib import Path


HEADER = "===== 오류 (이 부분을 복사해서 전달) ====="
FOOTER = "===== 끝 ====="


def operator_error(output, stage, rc):
    if isinstance(output, bytes):
        output = output.decode("utf-8-sig")
    lines = output.splitlines()
    starts = [i for i, line in enumerate(lines) if line == HEADER]
    assert len(starts) == 1, output
    block = lines[starts[0]:]
    assert 5 <= len(block) <= 15 and block[-1] == FOOTER, output
    assert block[1] == "단계: {}   종료 코드: {}".format(stage, rc), output
    assert block[2].startswith("원인: ") and len(block[2]) > len("원인: "), output
    assert len(block[2][len("원인: "):]) <= 200 and all(len(line) <= 200 for line in block[3:-2]), output
    assert block[-2].startswith("로그: "), output
    path = Path(block[-2][len("로그: "):])
    assert path.is_absolute() and path.name.endswith(".share.log") and path.is_file(), output
    return path


def assert_secret_absent(secret, share, *streams):
    raw = share.with_name(share.name[:-len(".share.log")])
    artifacts = streams + (raw.read_bytes(), share.read_bytes())
    assert all(secret not in artifact for artifact in artifacts), "Synthetic secret escaped into output or a log"
