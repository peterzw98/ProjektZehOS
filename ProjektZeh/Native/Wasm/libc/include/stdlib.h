/* ZehOS: minimale freistehende C-Bibliothek fuer die Wasm-Laufzeit (WAMR); nur die tatsaechlich benoetigten Teile. */
#pragma once
#include <stddef.h>
void* malloc(size_t size);
void* calloc(size_t count, size_t size);
void* realloc(void* pointer, size_t size);
void free(void* pointer);
_Noreturn void abort(void);
long strtol(const char* text, char** end, int base);
long long strtoll(const char* text, char** end, int base);
unsigned long long strtoull(const char* text, char** end, int base);
double strtod(const char* text, char** end);
