"""Validate the JSON inputs shared by deployment tools and the private guide."""

import json
import os
from pathlib import Path, PurePosixPath, PureWindowsPath
import re
import stat


class SiteValuesError(ValueError):
    pass


VERSION = r"(?:0|[1-9][0-9]{0,8})\.(?:0|[1-9][0-9]{0,8})\.(?:0|[1-9][0-9]{0,8})"
ACCOUNT = r"[a-z_][a-z0-9_.-]{0,63}"
FIELDS = {
    "server": {"account": ACCOUNT, "version": VERSION, "sha256": r"[a-f0-9]{64}",
               "archive": PurePosixPath, "previousConfig": PurePosixPath,
               "previousVersion": VERSION},
    "linux": {"account": ACCOUNT, "version": VERSION, "commit": r"[a-f0-9]{40}", "launcher": PurePosixPath,
              "config": PurePosixPath},
    "windows": {"account": r'[^\\/\x00-\x1f\x7f:"<>|?*\x60]+\\[^\\/\x00-\x1f\x7f:"<>|?*\x60]+',
                "version": VERSION, "commit": r"[a-f0-9]{40}",
                "launcher": PureWindowsPath, "config": PureWindowsPath},
}
FIELDS["windowsPc2"] = FIELDS["windows"]
TRANSFER_FIELDS = {"serverInbox": PurePosixPath, "windowsPc1Zip": PureWindowsPath}
OPTIONAL_FIELDS = {"server": ("previousConfig", "previousVersion"),
                   "windows": ("account",),
                   "windowsPc2": ("account",),
                   "transfer": ("linuxStreamingPath", "linuxStreamingGroup")}


def invalid(field):
    return SiteValuesError("값 파일을 지정하거나 값 블록부터 실행하세요 · " + field)


def unique_object(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise invalid("siteValues")
        result[key] = value
    return result


def validate_section(name, data, fields):
    if not isinstance(data, dict) or data.keys() - fields.keys():
        raise invalid(name)
    for field, rule in fields.items():
        value = data.get(field)
        if field in OPTIONAL_FIELDS.get(name, ()) and (field not in data or value == ""):
            data.pop(field, None)
            continue
        valid = isinstance(value, str) and bool(value.strip()) and len(value) <= 4096
        if valid and isinstance(rule, str):
            valid = re.fullmatch(rule, value) is not None
        elif valid:
            path = rule(value)
            valid = (not any(ord(char) < 32 or ord(char) == 127 for char in value)
                     and path.is_absolute() and ".." not in path.parts)
            if valid and rule is PureWindowsPath:
                valid = re.fullmatch(r"[A-Za-z]:", path.drive) is not None and all(
                    not part.endswith((" ", ".")) and not re.search(r'[:<>"|?*]', part)
                    for part in path.parts[1:])
        if not valid:
            raise invalid(name + "." + field)


def load_site_values(path, required, generated=None, private=False):
    if path is None or not Path(path).is_absolute():
        raise invalid("siteValues")
    try:
        flags = os.O_RDONLY | getattr(os, "O_NONBLOCK", 0) | getattr(os, "O_BINARY", 0)
        if private:
            flags |= os.O_NOFOLLOW
        with os.fdopen(os.open(str(path), flags), "rb") as stream:
            info = os.fstat(stream.fileno())
            if not stat.S_ISREG(info.st_mode):
                raise invalid("siteValues")
            if private and (info.st_uid != os.getuid() or info.st_nlink != 1 or stat.S_IMODE(info.st_mode) != 0o600):
                raise invalid("siteValues")
            payload = stream.read(131073)
        if len(payload) > 131072:
            raise invalid("siteValues")
        data = json.loads(payload.decode("utf-8-sig"), object_pairs_hook=unique_object)
    except (OSError, ValueError, RecursionError):
        raise invalid("siteValues") from None
    allowed = {"schemaVersion"} | FIELDS.keys()
    if generated is not None:
        allowed.add("transfer")
    if not isinstance(data, dict) or data.keys() - allowed:
        raise invalid("siteValues")
    if type(data.get("schemaVersion")) is not int or data["schemaVersion"] != 1:
        raise invalid("schemaVersion")
    for name, fields in (generated or {}).items():
        if isinstance(data.get(name), dict):
            for field, value in fields.items():
                if data[name].setdefault(field, value) != value:
                    raise invalid(name + "." + field)
    for name in FIELDS:
        if name in data or name in required:
            validate_section(name, data.get(name), FIELDS[name])
    if "transfer" in data:
        transfer_fields = dict(TRANSFER_FIELDS)
        transfer_fields.update(linuxStreamingPath=PurePosixPath, linuxStreamingGroup=ACCOUNT)
        if "windowsPc2" in data:
            transfer_fields["windowsPc2Zip"] = PureWindowsPath
        validate_section("transfer", data["transfer"], transfer_fields)
    return data
