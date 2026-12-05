// Nativer Test der WAMR-Bindung ohne Wasm-Laufzeit (N5-K, ersetzt die wasm3-Bruecke der frueheren ABI-Tests): ruft die
// echten Wrapper aus zehos_host_wamr.c mit den Argumenten, die AOT-Code uebergaebe, auf einen 64-KiB-Gastspeicher dieses
// Tests. Gastadressen ("*" in ZEHOS_HOST_FUNCTIONS) kommen wie aus AOT-Code als Hostzeiger Basis + Offset an, auch wenn
// der Offset ausserhalb liegt: Die Pruefung in guest_offsets und zehos_host_core.c muss dann trappen. Die wenigen
// WAMR-Funktionen der Wrapper sind Stubs; das Uebrige der Datei entfernt der Linker (--gc-sections).
// Grenze: Die Vorpruefung, die wamrc-Code fuer bekannte WASI-Importe selbst macht (erstes Byte), ist hier nicht enthalten.
#include <stdio.h>
// WAMR_CALL_ABORT_HOST: should_exit setzt den Abbruchmerker beim eingestellten Aufruf (test_wasm_abort_native.py).
#ifdef WAMR_CALL_ABORT_HOST
#include "wasm-abort-host.c"
#else
#include "wasm-input-host.c"
#endif
#include "zehos_host_wamr.c"

#if !defined(__x86_64__)
#error "wamr-call-host ruft die Wrapper ueber einen einheitlichen Zeigertyp mit 64-Bit-Argumenten auf (x86-64 SysV)"
#endif

enum { TEST_MEMORY_MAX = 1 << 20 };
static uint8_t memory[TEST_MEMORY_MAX];
static size_t memory_size;
static zehos_wamr_run run;
static const char* exception;

wasm_module_inst_t wasm_runtime_get_module_inst(wasm_exec_env_t env) { (void)env; return NULL; }
void* wasm_runtime_get_user_data(wasm_exec_env_t env) { (void)env; return &run; }
void* wasm_runtime_addr_app_to_native(wasm_module_inst_t instance, uint64_t offset)
{
    (void)instance;
    return offset < memory_size ? memory + offset : NULL;
}
bool wasm_runtime_get_native_addr_range(wasm_module_inst_t instance, uint8_t* pointer, uint8_t** start, uint8_t** end)
{
    (void)instance;
    if (pointer < memory || pointer >= memory + memory_size) return false;
    *start = memory;
    *end = memory + memory_size;
    return true;
}
void wasm_runtime_set_exception(wasm_module_inst_t instance, const char* text) { (void)instance; exception = text; }

// Beginnt einen Lauf wie zehos_wasm_run_aot: frischer Kontext, kein Abbruchmerker, genullter Speicher der Groesse size.
int wamr_test_begin(uint32_t size)
{
    if (size > TEST_MEMORY_MAX) return 0;
    zehos_host_set_abort(0);
    memset(&run, 0, sizeof(run));
    zehos_host_context_init(&run.context);
    memset(memory, 0, sizeof(memory));
    memory_size = size;
    exception = NULL;
    return 1;
}

// Endet einen Lauf wie zehos_wasm_run_aot: offene Dateien werden auf jedem Weg geschlossen.
void wamr_test_end(void) { zehos_host_context_close_files(&run.context); }

uint8_t* wamr_test_memory(void) { return memory; }
// Setzt den Abbruchmerker wie der Ueberwachungsthread des Kernels (zehos_host_set_abort bleibt sonst lokal).
void wamr_test_set_abort(int32_t on) { zehos_host_set_abort(on); }
int32_t wamr_test_exit_code(void) { return run.context.exitCode; }

// Ergebnis: 0 weiter, 1 Trap (Text in message), 2 proc_exit, 3 Abbruch. *result gilt nur bei 0 und Ergebnis i.
int wamr_test_call(const char* module, const char* name, const uint64_t* args, uint32_t count, uint32_t* result,
    char* message, uint32_t messageLength)
{
    typedef uint32_t (*wrapper)(wasm_exec_env_t, uint64_t, uint64_t, uint64_t, uint64_t, uint64_t, uint64_t, uint64_t,
        uint64_t, uint64_t);
    copy_message(message, messageLength, "");
    for (size_t index = 0; index < ZEHOS_WAMR_BINDINGS; index++)
    {
        if (strcmp(bindings[index].module, module) != 0 || strcmp(bindings[index].symbol.symbol, name) != 0) continue;
        const char* params = bindings[index].params;
        if (strlen(params) != count || count > 9) return -1;
        uint64_t slots[9] = { 0 };
        for (uint32_t arg = 0; arg < count; arg++)
            slots[arg] = params[arg] == '*' ? (uint64_t)(uintptr_t)memory + (uint32_t)args[arg] : args[arg];
        exception = NULL;
        uint32_t value = ((wrapper)bindings[index].symbol.func_ptr)((wasm_exec_env_t)&run, slots[0], slots[1], slots[2],
            slots[3], slots[4], slots[5], slots[6], slots[7], slots[8]);
        if (exception == NULL)
        {
            if (result != NULL) *result = value;
            return 0;
        }
        copy_message(message, messageLength, exception);
        if (run.exited) return 2;
        if (exception == abort_exception) return 3;
        return 1;
    }
    return -1;
}
