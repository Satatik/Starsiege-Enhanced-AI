"""Ask Windows to validate a PE image without executing or loading its code.

Creates and immediately closes a SEC_IMAGE_NO_EXECUTE section. No view,
process, thread, entry point, import, TLS callback or DLL code is invoked.
Microsoft API contract: https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-createfilemappinga
"""
import ctypes
from ctypes import wintypes
import json
import msvcrt
from pathlib import Path
import sys


def validate(path):
    kernel = ctypes.WinDLL('kernel32', use_last_error=True)
    create = kernel.CreateFileMappingW
    create.argtypes = [wintypes.HANDLE, ctypes.c_void_p, wintypes.DWORD,
                       wintypes.DWORD, wintypes.DWORD, wintypes.LPCWSTR]
    create.restype = wintypes.HANDLE
    close = kernel.CloseHandle
    close.argtypes = [wintypes.HANDLE]
    close.restype = wintypes.BOOL
    with Path(path).open('rb') as file:
        mapping = create(msvcrt.get_osfhandle(file.fileno()), None, 0x11000002, 0, 0, None)
        error = 0 if mapping else ctypes.get_last_error()
        if mapping:
            close(mapping)
    return {'path': str(path), 'accepted': bool(mapping), 'winerror': error,
            'method': 'SEC_IMAGE_NO_EXECUTE section creation only', 'code_executed': False}


if __name__ == '__main__':
    results = [validate(path) for path in sys.argv[1:]]
    print(json.dumps(results, indent=2))
    sys.exit(0 if results and all(r['accepted'] for r in results) else 1)
