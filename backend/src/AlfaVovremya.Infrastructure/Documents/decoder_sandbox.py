"""Run the fixed PDF and OCR utilities without network access or inherited API credentials."""
import ctypes
import errno
import os
import sys

PROGRAMS = {"pdfinfo", "pdfdetach", "pdfimages", "pdftotext", "pdftoppm", "tesseract"}


def isolate():
    lib = ctypes.CDLL("libseccomp.so.2")
    lib.seccomp_init.argtypes = [ctypes.c_uint32]
    lib.seccomp_init.restype = ctypes.c_void_p
    lib.seccomp_syscall_resolve_name.argtypes = [ctypes.c_char_p]
    lib.seccomp_rule_add.argtypes = [ctypes.c_void_p, ctypes.c_uint32, ctypes.c_int, ctypes.c_uint]
    lib.seccomp_load.argtypes = [ctypes.c_void_p]
    lib.seccomp_release.argtypes = [ctypes.c_void_p]
    ctx = lib.seccomp_init(0x7fff0000)  # SCMP_ACT_ALLOW
    if not ctx:
        raise RuntimeError("seccomp init")
    try:
        for name in (b"socket", b"socketpair", b"connect", b"socketcall", b"io_uring_setup",
                     b"ptrace", b"process_vm_readv", b"pidfd_getfd"):
            nr = lib.seccomp_syscall_resolve_name(name)
            if nr >= 0 and lib.seccomp_rule_add(ctx, 0x00050000 | errno.EPERM, nr, 0) != 0:
                raise RuntimeError("seccomp rule")
        if lib.seccomp_load(ctx) != 0:
            raise RuntimeError("seccomp load")
    finally:
        lib.seccomp_release(ctx)


if __name__ == "__main__":
    if sys.argv[1] not in PROGRAMS:
        sys.exit(2)
    isolate()
    binary = "/usr/bin/" + sys.argv[1]
    os.execve(binary, sys.argv[1:], {"LC_ALL": "C", "OMP_THREAD_LIMIT": "1", "PATH": "/usr/bin:/bin"})
