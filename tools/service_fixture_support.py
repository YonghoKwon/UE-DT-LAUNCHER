"""Control signed synthetic payloads and observe runtime completion in published tests."""
import json
import os
from pathlib import Path
import sys
import time

PAYLOAD = Path(__file__).with_name('service_fixture_payload.py')
PAYLOAD_NAME = 'service-payload.py'
PAYLOAD_ARGUMENTS = ['/d', '/c', 'python service-payload.py'] if os.name == 'nt' else ['--service-fixture', sys.executable]
SERVICE_ENTRY = 'if [ "${1:-}" = "--service-fixture" ]; then shift; exec "$1" service-payload.py; fi\n'


def use_fixture_python(environment):
    if os.name == 'nt':
        environment['PATH'] = str(Path(sys.executable).parent) + os.pathsep + environment.get('PATH', '')


if os.name == 'nt':
    import ctypes
    from ctypes import wintypes
    import msvcrt

    kernel = ctypes.WinDLL('kernel32', use_last_error=True)
    kernel.CreateFileW.argtypes = [wintypes.LPCWSTR, wintypes.DWORD, wintypes.DWORD, ctypes.c_void_p,
                                   wintypes.DWORD, wintypes.DWORD, wintypes.HANDLE]
    kernel.CreateFileW.restype = wintypes.HANDLE
    kernel.CloseHandle.argtypes = [wintypes.HANDLE]
    invalid_handle = ctypes.c_void_p(-1).value

    def open_runtime_snapshot(path, flags):
        # Match the product's read access and read/delete sharing during atomic publication.
        handle = kernel.CreateFileW(path, 0x80000000, 0x00000005, None, 3, 0, None)
        if handle == invalid_handle:
            error = ctypes.WinError(ctypes.get_last_error())
            if error.winerror in (2, 3):
                raise FileNotFoundError from error
            raise error
        try:
            return msvcrt.open_osfhandle(handle, os.O_RDONLY | os.O_BINARY)
        except OSError:
            kernel.CloseHandle(handle)
            raise
else:
    open_runtime_snapshot = None


def read_runtime(path):
    with open(path, encoding='utf-8', opener=open_runtime_snapshot) as record:
        return json.load(record)


def wait_runtime(path, timeout, attempt=None):
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        try:
            record = read_runtime(path)
        except FileNotFoundError:
            record = None
        if record and record['state'] == 0:
            if attempt is None or (record['attemptId'] == attempt and record['origin'] == 'supervisor-completed'):
                return
        time.sleep(.05)
    raise AssertionError('No supervised completion')


class Payload:
    def __init__(self, installation):
        self.installation = installation
        self.started = installation / 'started.txt'
        self.release = installation / 'release.txt'
        self.ended = installation / 'ended.txt'

    def reset(self):
        for marker in (self.started, self.release, self.ended):
            marker.unlink(missing_ok=True)

    def finish(self, runtime, timeout):
        import psutil

        deadline = time.monotonic() + timeout
        record = read_runtime(runtime)
        assert record['state'] == 2, 'Held synthetic payload was not Running'
        try:
            host = psutil.Process(record['host']['pid'])
        except psutil.NoSuchProcess as error:
            raise AssertionError('Held synthetic payload lost its supervisor') from error
        self.release.touch()
        wait_runtime(runtime, max(0, deadline - time.monotonic()), record['attemptId'])
        # The supervisor publishes Quiescent while it still holds the runtime update lock.
        # Wait for the owned supervisor to exit before a subsequent mutation proof.
        host.wait(timeout=max(0, deadline - time.monotonic()))
        assert self.ended.exists(), 'Synthetic payload did not finish naturally'

    def release_if_installed(self):
        if self.installation.is_dir():
            self.release.touch()
