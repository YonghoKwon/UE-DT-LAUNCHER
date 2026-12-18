"""Offer to add a Linux account's ~/bin to its Bash login PATH."""

import fcntl
import os
from pathlib import Path
import pwd
import select
import stat
import subprocess
import sys


PATH_LINE = 'export PATH="$HOME/bin:$PATH"'
BASH_PROFILES = (".bash_profile", ".bash_login", ".profile")


def has_bin(path, home):
    return any(os.path.isabs(entry) and os.path.normpath(entry) == str(home / "bin")
               for entry in path.split(os.pathsep))


def login_path(account):
    # The invoking terminal's PATH may have been changed since login.
    env = {key: value for key, value in os.environ.items() if key in ("LANG", "LC_ALL", "TERM")}
    env.update(HOME=account.pw_dir, USER=account.pw_name, LOGNAME=account.pw_name,
               SHELL=account.pw_shell, PATH="/usr/local/bin:/usr/bin:/bin")
    result = subprocess.run([account.pw_shell, "--login", "-ic",
                             "printf '\\0uedt-login-path\\0%s\\0' \"$PATH\""],
                            env=env, cwd=account.pw_dir, stdin=subprocess.DEVNULL,
                            stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, timeout=5)
    _, sep, tail = result.stdout.rpartition(b"\0uedt-login-path\0")
    if not sep or b"\0" not in tail or result.returncode:
        return None
    return os.fsdecode(tail.split(b"\0", 1)[0])


def profile_entry(directory, name):
    try:
        return os.stat(name, dir_fd=directory, follow_symlinks=False)
    except FileNotFoundError:
        return None


def bash_profile(directory):
    for name in BASH_PROFILES:
        entry = profile_entry(directory, name)
        if entry is not None:
            return name, entry
    return BASH_PROFILES[0], None


def same_profile(left, right):
    if left is None or right is None:
        return left is right
    return os.path.samestat(left, right) and left.st_ctime_ns == right.st_ctime_ns


def writable_profile(entry, uid):
    return (entry is not None and stat.S_ISREG(entry.st_mode) and entry.st_uid == uid and
            entry.st_nlink == 1)


def append_profile(directory, name, expected, uid):
    selected, entry = bash_profile(directory)
    if selected != name or not same_profile(entry, expected):
        return False
    flags = os.O_NOFOLLOW | os.O_NONBLOCK | os.O_RDWR | os.O_APPEND
    if expected is None:
        flags |= os.O_CREAT | os.O_EXCL
    fd = os.open(name, flags, 0o600, dir_fd=directory)
    with os.fdopen(fd, "a+b") as stream:
        fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
        opened = os.fstat(fd)
        selected, entry = bash_profile(directory)
        if (selected != name or not writable_profile(opened, uid) or not same_profile(opened, entry) or
                (expected is not None and not same_profile(opened, expected))):
            return False
        stream.seek(0)
        if any(line.rstrip(b"\r\n").strip() == PATH_LINE.encode("ascii") for line in stream):
            return False
        stream.write(("\n" + PATH_LINE + "\n").encode("ascii"))
        stream.flush()
        os.fsync(fd)
    return True


def offer_path(command, show_only=False):
    uid = os.geteuid()
    if uid == 0:
        return
    tty = None
    if not show_only and sys.stdin.isatty():
        try:
            tty = open("/dev/tty", "w", encoding="utf-8")
        except OSError:
            pass
    output = tty if tty is not None else sys.stdout

    def say(text):
        print(text, file=output, flush=True)

    def relogin():
        say("열려 있는 셸의 PATH는 바뀌지 않습니다. 로그아웃한 뒤 같은 계정으로 다시 로그인하세요.")

    def manual(path=None):
        destination = str(path) if path is not None else "이 계정의 Bash 로그인 시작 파일"
        say("직접 추가하려면 {}에 이 한 줄을 넣으세요.".format(destination))
        say(PATH_LINE)
        relogin()
        say("지금은 ~/bin/{}로 같은 명령을 실행할 수 있습니다.".format(command))

    directory = None
    try:
        account = pwd.getpwuid(uid)
        home = Path(account.pw_dir)
        if Path(account.pw_shell).name != "bash":
            say("이 계정의 로그인 셸을 확인하세요.")
            manual()
            return
        path = login_path(account)
        if path is None:
            say("새 로그인 셸의 PATH를 확인할 수 없습니다.")
            manual()
            return
        if has_bin(path, home):
            if not has_bin(os.environ.get("PATH", ""), home):
                relogin()
            return
        directory = os.open(str(home), os.O_DIRECTORY | os.O_NOFOLLOW)
        if os.fstat(directory).st_uid != uid:
            manual()
            return
        name, entry = bash_profile(directory)
        target = home / name
        if entry is not None and not writable_profile(entry, uid):
            say("{}의 링크 또는 소유권을 확인하세요.".format(target))
            manual()
            return
        if tty is None or select.select([sys.stdin], [], [], 0)[0]:
            manual(target)
            return
        say("{}에 이 한 줄을 추가하려면 path를 입력하고 Enter, 건너뛰려면 Enter를 누르세요.".format(target))
        say(PATH_LINE)
        ready, _, _ = select.select([sys.stdin], [], [], 20)
        if not ready or sys.stdin.readline().rstrip("\r\n") != "path":
            manual(target)
            return
        if append_profile(directory, name, entry, uid):
            say("PATH 설정 완료 · " + str(target))
            relogin()
        else:
            say("시작 파일에 같은 설정이 있거나 확인 뒤 파일이 바뀌었습니다.")
            manual(target)
    except (OSError, KeyError, subprocess.SubprocessError, KeyboardInterrupt):
        say("PATH 설정을 마치지 못했습니다.")
        manual()
    finally:
        if directory is not None:
            os.close(directory)
        if tty is not None:
            tty.close()


if __name__ == "__main__":
    offer_path(sys.argv[1], show_only="--show-only" in sys.argv[2:])
