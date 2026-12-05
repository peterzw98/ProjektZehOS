"""Baut scripts/tests/wamr-call-host.c mit den echten WAMR-Wrappern und dem Host-Kern als gemeinsame Bibliothek
(gcc, x86-64 Linux); genutzt von test_wasm_input_native.py und test_wasm_abort_native.py."""
import ctypes
import os
from pathlib import Path
import platform
import shutil
import subprocess

ROOT = Path(__file__).resolve().parents[2]
AVAILABLE = bool(shutil.which("gcc")) and os.name == "posix" and platform.machine() == "x86_64"


def build_library(folder, *defines):
    """Uebersetzt nach folder/wamr-call.so und laedt die Bibliothek; defines z. B. "WAMR_CALL_ABORT_HOST"."""
    host = ROOT / "ProjektZeh/Native/Wasm/host"
    wamr = ROOT / "ProjektZeh/ThirdParty/wamr/core"
    includes = [host, host.parent / "wamr-platform", wamr / "shared/platform/include", wamr / "shared/utils",
                wamr / "iwasm/include", ROOT / "scripts/tests"]
    library = Path(folder) / "wamr-call.so"
    exports = Path(folder) / "exports.map"
    # Nur die Test-Schnittstelle exportieren; Host- und WAMR-Namen bleiben lokal.
    exports.write_text("{ global: wamr_test_*; *_test_*; local: *; };\n")
    subprocess.run(["gcc", "-std=gnu17", "-shared", "-fPIC", "-O1", "-Wall", "-Werror", "-ffunction-sections", "-fdata-sections",
                    "-Wl,--gc-sections", f"-Wl,--version-script={exports}", "-DZEHOS_WASM_AOT", "-DBH_PLATFORM_ZEHOS",
                    "-DBUILD_TARGET_X86_64", "-DWASM_ENABLE_AOT=1", *(f"-D{name}" for name in defines),
                    *(f"-I{path}" for path in includes), str(ROOT / "scripts/tests/wamr-call-host.c"),
                    str(host / "zehos_host_core.c"), "-o", str(library)], check=True)
    lib = ctypes.CDLL(str(library))
    lib.wamr_test_call.argtypes = [ctypes.c_char_p, ctypes.c_char_p, ctypes.POINTER(ctypes.c_uint64), ctypes.c_uint32,
                                   ctypes.POINTER(ctypes.c_uint32), ctypes.c_char_p, ctypes.c_uint32]
    lib.wamr_test_set_abort.argtypes = [ctypes.c_int32]
    return lib


def call(lib, module, name, *args):
    """Ein Hostaufruf wie aus AOT-Code: (Ergebnis von wamr_test_call, Rueckgabewert, Text)."""
    values = (ctypes.c_uint64 * max(1, len(args)))(*args)
    result = ctypes.c_uint32()
    message = ctypes.create_string_buffer(512)
    status = lib.wamr_test_call(module.encode(), name.encode(), values, len(args), ctypes.byref(result), message,
                                len(message))
    return status, result.value, message.value.decode()
