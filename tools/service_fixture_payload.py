"""Signed synthetic service payload held until its owning test requests a normal exit."""
from pathlib import Path
import time


def main():
    Path('started.txt').touch()
    deadline = time.monotonic() + 30
    while not Path('release.txt').exists():
        if time.monotonic() >= deadline:
            return 1
        time.sleep(.02)
    Path('ended.txt').touch()
    return 0


if __name__ == '__main__':
    raise SystemExit(main())
