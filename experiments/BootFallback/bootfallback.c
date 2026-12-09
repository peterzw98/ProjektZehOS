// Versuch N4: kleines UEFI-Programm vor Limine. Es zaehlt Fehlversuche in boot/zehos-slots.txt und waehlt den Startplatz.
// Freistehend, ohne libc und ohne gnu-efi; nur die benutzten Felder der UEFI-Tabellen haben echte Typen (UEFI 2.10, Kap. 4, 7, 9, 13).
// Protokoll: docs/superpowers/plans/2026-12-09-pakete-ap-n4-rueckfall-prototyp.md. Kein Produktcode.

typedef unsigned char u8;
typedef unsigned short c16;
typedef unsigned int u32;
typedef unsigned long long u64;
typedef u64 status;
typedef void *handle;
#define EFIAPI __attribute__((ms_abi))
#define ERR(n) (0x8000000000000000ull | (n))
#define OK 0ull
#define NOT_FOUND ERR(14)
#define VOLUME_CORRUPTED ERR(10)
#define TODO(name) void *name

typedef struct { u32 a; unsigned short b, c; u8 d[8]; } guid;
static const guid LOADED_IMAGE = {0x5B1B31A1, 0x9562, 0x11d2, {0x8E, 0x3F, 0x00, 0xA0, 0xC9, 0x69, 0x72, 0x3B}};
static const guid SIMPLE_FS = {0x964e5b22, 0x6459, 0x11d2, {0x8e, 0x39, 0x00, 0xa0, 0xc9, 0x69, 0x72, 0x3b}};
static const guid DEVICE_PATH = {0x09576e91, 0x6d3f, 0x11d2, {0x8e, 0x39, 0x00, 0xa0, 0xc9, 0x69, 0x72, 0x3b}};
static const guid FILE_INFO = {0x09576e92, 0x6d3f, 0x11d2, {0x8e, 0x39, 0x00, 0xa0, 0xc9, 0x69, 0x72, 0x3b}};

typedef struct { u8 type, sub, length[2]; } node;

typedef struct file {
    u64 revision;
    status(EFIAPI *open)(struct file *, struct file **, const c16 *, u64 mode, u64 attributes);
    status(EFIAPI *close)(struct file *);
    status(EFIAPI *delete)(struct file *);
    status(EFIAPI *read)(struct file *, u64 *, void *);
    status(EFIAPI *write)(struct file *, u64 *, const void *);
    TODO(get_position); TODO(set_position);
    status(EFIAPI *get_info)(struct file *, const guid *, u64 *, void *);
    status(EFIAPI *set_info)(struct file *, const guid *, u64, void *);
    status(EFIAPI *flush)(struct file *);
} file;

typedef struct { u64 size, file_size, physical; u8 times[48]; u64 attribute; c16 name[64]; } file_info;
typedef struct fs { u64 revision; status(EFIAPI *open_volume)(struct fs *, file **); } fs;

typedef struct {
    u32 revision; handle parent; void *system; handle device; node *path; void *reserved;
    u32 options_size; void *options; void *base; u64 size; u32 code, data; void *unload;
} loaded_image;

typedef struct out { void *reset; status(EFIAPI *print)(struct out *, const c16 *); } out;

typedef struct {
    u8 header[24];
    TODO(raise_tpl); TODO(restore_tpl);
    TODO(allocate_pages); TODO(free_pages); TODO(memory_map);
    status(EFIAPI *allocate)(u32 type, u64 size, void **);
    TODO(free);
    status(EFIAPI *create_event)(u32 type, u64 tpl, void(EFIAPI *)(void *, void *), void *, void **);
    status(EFIAPI *set_timer)(void *event, u32 type, u64 time);
    TODO(wait_event); TODO(signal_event); TODO(close_event); TODO(check_event);
    TODO(install); TODO(reinstall); TODO(uninstall);
    status(EFIAPI *handle_protocol)(handle, const guid *, void **);
    TODO(reserved); TODO(register_notify); TODO(locate_handle); TODO(locate_path); TODO(install_table);
    status(EFIAPI *load_image)(u8 policy, handle parent, node *, void *, u64, handle *);
    status(EFIAPI *start_image)(handle, u64 *, c16 **);
    TODO(exit); TODO(unload); TODO(exit_boot);
    TODO(monotonic);
    status(EFIAPI *stall)(u64);
    status(EFIAPI *watchdog)(u64 seconds, u64 code, u64, c16 *);
} boot_services;

typedef struct {
    u8 header[24];
    TODO(get_time); TODO(set_time); TODO(get_wakeup); TODO(set_wakeup); TODO(set_map); TODO(convert);
    TODO(get_variable); TODO(next_variable); TODO(set_variable); TODO(monotonic);
    void(EFIAPI *reset)(u32 type, status, u64, void *);
} runtime_services;

typedef struct {
    u8 header[24]; c16 *vendor; u32 revision;
    handle in_handle; void *in; handle out_handle; out *console; handle err_handle; void *err;
    runtime_services *runtime; boot_services *boot;
} system_table;

static system_table *st;
static boot_services *bs;

// clang darf fuer Initialisierungen und Schleifen memset/memcpy aufrufen; freistehend gibt es sie nur, wenn wir sie stellen.
void *memset(void *target, int value, u64 count) { volatile u8 *p = target; while (count--) *p++ = (u8)value; return target; }
void *memcpy(void *target, const void *source, u64 count) { volatile u8 *p = target; const u8 *q = source; while (count--) *p++ = *q++; return target; }

static void say(const c16 *text) { st->console->print(st->console, text); }
static void say_ascii(const char *text) { c16 one[2] = {0, 0}; while (*text) { one[0] = (c16)*text++; say(one); } }
static void say_hex(u64 value) { char text[17]; for (int i = 0; i < 16; i++) text[i] = "0123456789abcdef"[(value >> (60 - 4 * i)) & 15]; text[16] = 0; say_ascii(text); }
static void line(const char *text) { say(L"N4: "); say_ascii(text); say(L"\r\n"); }
static status fail(const char *what, status code) { say(L"N4: FEHLER "); say_ascii(what); say(L" "); say_hex(code); say(L"\r\n"); return code; }

// --- Zustandsdatei: dieselben Regeln wie BootSlots.Parse (K1a); einzige Abweichung: mit Probe ist tries=0 gueltig (letzter Versuch laeuft).

#define MAXIMUM 512
typedef struct { char active, trial; int tries; char a[24], b[24], rejected[24]; } slots; // trial 0 = none; Version "" = empty/none

// Eine Komponente wie UpdateVersion.ParsePart: Ziffern, keine fuehrende Null, hoechstens int.MaxValue.
static int part(const char **p, char end) {
    u64 value = 0; const char *start = *p;
    while (**p >= '0' && **p <= '9') { value = value * 10 + (u64)(**p - '0'); if (value > 2147483647) return 0; (*p)++; }
    if (*p == start || (*p - start > 1 && *start == '0') || **p != end) return 0;
    (*p)++; return 1;
}
static int take(const char **p, const char *text) { while (*text) if (*(*p)++ != *text++) return 0; return 1; }
static int version(const char **p, const char *none, char *target) {
    const char *q = *p;
    if (take(&q, none) && *q == '\n') { *p = q + 1; target[0] = 0; return 1; }
    const char *start = q = *p;
    if (!part(&q, '.') || !part(&q, '.') || !part(&q, '\n') || q - start > 24) return 0;
    while (start < q - 1) *target++ = *start++;
    *target = 0; *p = q; return 1;
}
// text ist hinter dem Inhalt mit 0 abgeschlossen; eine 0 im Inhalt beendet das Lesen vor dem Ende und ist damit ein Fehler.
static int parse(const char *text, u64 size, slots *s) {
    if (size == 0 || size > MAXIMUM) return 0;
    const char *p = text;
    if (!take(&p, "zehos-slots 1\nactive=")) return 0;
    s->active = *p++;
    if ((s->active != 'a' && s->active != 'b') || !take(&p, "\na=") || !version(&p, "empty", s->a) ||
        !take(&p, "b=") || !version(&p, "empty", s->b) || !take(&p, "trial=")) return 0;
    const char *q = p;
    if (take(&q, "none\n")) { s->trial = 0; p = q; }
    else { s->trial = *p++; if ((s->trial != 'a' && s->trial != 'b') || *p++ != '\n') return 0; }
    if (!take(&p, "tries=") || *p < '0' || *p > '9') return 0;
    s->tries = *p++ - '0';
    if (!take(&p, "\nrejected=") || !version(&p, "none", s->rejected) || !take(&p, "end\n") || (u64)(p - text) != size) return 0;
    if (!(s->active == 'a' ? s->a : s->b)[0]) return 0;
    return s->trial ? (s->trial == 'a' ? s->a : s->b)[0] != 0 : s->tries == 0;
}
static char *put(char *p, const char *text) { while (*text) *p++ = *text++; return p; }
static u64 format(const slots *s, char *text) {
    char *p = put(text, "zehos-slots 1\nactive="); *p++ = s->active;
    p = put(put(p, "\na="), s->a[0] ? s->a : "empty");
    p = put(put(p, "\nb="), s->b[0] ? s->b : "empty");
    p = put(p, "\ntrial="); if (s->trial) *p++ = s->trial; else p = put(p, "none");
    p = put(p, "\ntries="); *p++ = (char)('0' + s->tries);
    p = put(put(p, "\nrejected="), s->rejected[0] ? s->rejected : "none");
    return (u64)(put(p, "\nend\n") - text);
}

// --- Dateien auf der ESP, von der das Programm selbst kommt

#define STATE L"\\boot\\zehos-slots.txt"
#define STATE_NEW L"\\boot\\zehos-slots.new"
#define CONFIG L"\\boot\\limine\\limine.conf"
#define CONFIG_NEW L"\\boot\\limine\\limine.new"
enum { READ = 1, WRITE = 2 };
#define CREATE 0x8000000000000000ull

// Liest hoechstens limit Bytes plus eines; size > limit heisst "zu gross".
static status load(file *root, const c16 *path, char *target, u64 limit, u64 *size) {
    file *f; status r = root->open(root, &f, path, READ, 0);
    if (r) return r;
    *size = 0;
    while (*size <= limit) {
        u64 count = limit + 1 - *size;
        if ((r = f->read(f, &count, target + *size)) || count == 0) break;
        *size += count;
    }
    f->close(f);
    if (!r && *size <= limit) target[*size] = 0;
    return r;
}

static status rename(file *root, const c16 *from, const c16 *to) {
    file *f; status r = root->open(root, &f, from, READ | WRITE, 0);
    if (r) return r;
    file_info info; u64 size = sizeof info;
    if (!(r = f->get_info(f, &FILE_INFO, &size, &info))) {
        u64 n = 0; do info.name[n] = to[n]; while (to[n++]);
        info.size = (u64)((u8 *)&info.name[n] - (u8 *)&info);
        r = f->set_info(f, &FILE_INFO, info.size, &info);
    }
    if (!r) r = f->flush(f);
    f->close(f); return r;
}
static status remove(file *root, const c16 *path) {
    file *f; status r = root->open(root, &f, path, READ | WRITE, 0);
    if (r) return r == NOT_FOUND ? OK : r;
    return f->delete(f); // schliesst f; nicht geloescht ist eine Warnung (Wert 2) und damit ungleich 0
}

// Neue Datei vollstaendig schreiben, dann umbenennen. UEFI kennt kein ersetzendes Umbenennen (FAT-Treiber: ACCESS_DENIED, wenn der Name
// belegt ist), deshalb wird die alte Datei dazwischen geloescht. In diesem Fenster gibt es nur die .new-Datei; der Leser nimmt dann sie.
static status replace(file *root, const c16 *path, const c16 *fresh, const char *text, u64 size) {
    status r = remove(root, fresh); if (r) return fail("alte .new loeschen", r);
    file *f; if ((r = root->open(root, &f, fresh, READ | WRITE | CREATE, 0))) return fail(".new anlegen", r);
    u64 count = size; r = f->write(f, &count, text);
    if (!r && count != size) r = VOLUME_CORRUPTED;
    if (!r) r = f->flush(f);
    status c = f->close(f); if (r || c) return fail(".new schreiben", r ? r : c);
    if ((r = remove(root, path))) return fail("alte Datei loeschen", r);
    if ((r = rename(root, fresh, path))) return fail("umbenennen", r);
    return OK;
}

// Gegenentwurf zu replace (Befund R7): gleich lange Datei an Ort und Stelle ueberschreiben. Der Inhalt liegt in einem Sektor; es wird kein
// Cluster angelegt oder freigegeben, deshalb kann ein Abbruch das Dateisystem nicht beschaedigen.
static status overwrite(file *root, const c16 *path, const char *text, u64 size) {
    file *f; status r = root->open(root, &f, path, READ | WRITE, 0);
    if (r) return fail("Zustand oeffnen", r);
    u64 count = size; r = f->write(f, &count, text);
    if (!r && count != size) r = VOLUME_CORRUPTED;
    if (!r) r = f->flush(f);
    status c = f->close(f); return r || c ? fail("Zustand ueberschreiben", r ? r : c) : OK;
}

static int same(const char *a, const char *b, u64 size) { while (size--) if (*a++ != *b++) return 0; return 1; }

// Weg (a) zu F1: fertige Datei boot/limine/limine-<platz>.conf nach limine.conf kopieren, aber nur bei Unterschied. Damit schreibt ein
// normaler Start nichts, und ein Abbruch mitten im Kopieren heilt beim naechsten Start von selbst.
#define CONFIG_MAXIMUM 4096
static status configure(file *root, char slot) {
    static char wanted[CONFIG_MAXIMUM + 2], current[CONFIG_MAXIMUM + 2];
    u64 wanted_size, current_size;
    status r = load(root, slot == 'a' ? L"\\boot\\limine\\limine-a.conf" : L"\\boot\\limine\\limine-b.conf", wanted, CONFIG_MAXIMUM, &wanted_size);
    if (r) return fail("Vorlage lesen", r);
    if (wanted_size == 0 || wanted_size > CONFIG_MAXIMUM) return fail("Vorlage Groesse", VOLUME_CORRUPTED);
    r = load(root, CONFIG, current, CONFIG_MAXIMUM, &current_size);
    if (!r && current_size == wanted_size && same(current, wanted, wanted_size)) return OK;
    line("limine.conf wird ersetzt");
    return replace(root, CONFIG, CONFIG_NEW, wanted, wanted_size);
}

static status decide(file *root, char *slot, int *probing) {
    static char text[MAXIMUM + 2]; u64 size; slots s;
    *slot = 'a'; *probing = 0; // Regel 4
    status r = load(root, STATE, text, MAXIMUM, &size);
    int fresh = 0;
    if (r == NOT_FOUND) { r = load(root, STATE_NEW, text, MAXIMUM, &size); fresh = !r; if (fresh) line("nur zehos-slots.new vorhanden"); }
    if (r) { line("Zustandsdatei fehlt oder unlesbar, Platz A"); return r == NOT_FOUND ? OK : fail("Zustand lesen", r); }
    if (!parse(text, size, &s)) { line("Zustandsdatei ungueltig, Platz A"); return OK; }
    *slot = s.active;
    if (!s.trial) {
        if (fresh) return rename(root, STATE_NEW, STATE);
        line("keine Probe"); return OK;
    }
#ifdef N4_INPLACE
    // Nur die Ziffer aendert sich. Sind die Versuche verbraucht, startet active ohne Schreiben; aufraeumen (trial, rejected) muss dann der Kernel.
    if (s.tries == 0) { line("Versuche verbraucht, Rueckfall"); return OK; }
    s.tries--;
    if (format(&s, text) == size && !(r = overwrite(root, STATE, text, size))) { *slot = s.trial; *probing = 1; line("Probe, ein Versuch weniger"); }
    return r;
#endif
    if (s.tries > 0) { s.tries--; *slot = s.trial; *probing = 1; line("Probe, ein Versuch weniger"); }
    else {
        const char *v = s.trial == 'a' ? s.a : s.b; char *t = s.rejected; while ((*t++ = *v++)) { }
        s.trial = 0; line("Versuche verbraucht, Rueckfall");
    }
    // Im Fenster-Fall (nur .new da) erst den alten Stand wieder an seinen Platz bringen, sonst loescht replace die einzige Kopie.
    if (fresh && (r = rename(root, STATE_NEW, STATE))) { *slot = s.active; *probing = 0; return fail("Fenster heilen", r); }
    size = format(&s, text);
    if ((r = replace(root, STATE, STATE_NEW, text, size))) {
        // Ohne gezaehlten Versuch darf die Probe nicht starten: sonst gaebe es unbegrenzt viele.
        *slot = s.active; *probing = 0;
    }
    return r;
}

static void EFIAPI expired(void *event, void *context) {
    (void)event; (void)context;
    st->runtime->reset(0, OK, 0, 0); // EfiResetCold
}

#ifdef N4_TCO
// Nur Gegenprobe: TCO-Waechter der Intel-ICH9 (QEMU q35). Er laeuft in der Hardware weiter, auch nach ExitBootServices.
static void outw(unsigned short port, unsigned short value) { __asm__ volatile("outw %0, %1" : : "a"(value), "Nd"(port)); }
static unsigned short inw(unsigned short port) { unsigned short v; __asm__ volatile("inw %1, %0" : "=a"(v) : "Nd"(port)); return v; }
static void outl(unsigned short port, u32 value) { __asm__ volatile("outl %0, %1" : : "a"(value), "Nd"(port)); }
static u32 inl(unsigned short port) { u32 v; __asm__ volatile("inl %1, %0" : "=a"(v) : "Nd"(port)); return v; }
static void tco(void) {
    outl(0xcf8, 0x8000f800); if ((inl(0xcfc) & 0xffff) != 0x8086) { line("kein Intel-LPC, TCO aus"); return; }
    outl(0xcf8, 0x8000f840); u32 base = inl(0xcfc) & 0xff80; if (!base) { line("PMBASE fehlt, TCO aus"); return; }
    outl(0xcf8, 0x8000f8f0); u32 rcba = inl(0xcfc); if (!(rcba & 1)) { line("RCBA aus, TCO aus"); return; }
    volatile u32 *gcs = (volatile u32 *)(u64)((rcba & 0xffffc000) + 0x3410);
    *gcs &= ~0x20u; // NO_REBOOT ist nach dem Einschalten gesetzt; ohne das Loeschen laeuft der Waechter ohne Folgen ab
    if (*gcs & 0x20) { line("NO_REBOOT bleibt gesetzt, TCO aus"); return; }
    unsigned short t = (unsigned short)(base + 0x60);
    outw(t + 8, inw(t + 8) | 0x800);                   // anhalten
    outw(t + 4, 8); outw(t + 6, 2);                    // alte Ablaufmarken loeschen
    outw(t + 0x12, (unsigned short)((N4_SECONDS * 10 / 6) / 2)); // Takt 0,6 s; der Reset kommt erst beim zweiten Ablauf
    outw(t, 1);                                       // neu laden
    outw(t + 8, inw(t + 8) & (unsigned short)~0x800);
    line("TCO-Waechter scharf");
}
#endif

static status chain(handle self, loaded_image *me, const c16 *path) {
    node *device; status r = bs->handle_protocol(me->device, &DEVICE_PATH, (void **)&device);
    if (r) return fail("Geraetepfad", r);
    u64 prefix = 0; node *n = device;
    while (n->type != 0x7f) { u64 l = n->length[0] | (u64)n->length[1] << 8; prefix += l; n = (node *)((u8 *)n + l); }
    u64 length = 0; while (path[length++]) { }
    u64 file_node = 4 + length * 2; u8 *buffer;
    if ((r = bs->allocate(2, prefix + file_node + 4, (void **)&buffer))) return fail("Speicher", r);
    memcpy(buffer, device, prefix);
    node *f = (node *)(buffer + prefix); f->type = 4; f->sub = 4; f->length[0] = (u8)file_node; f->length[1] = (u8)(file_node >> 8);
    memcpy(f + 1, path, length * 2);
    node *e = (node *)(buffer + prefix + file_node); e->type = 0x7f; e->sub = 0xff; e->length[0] = 4; e->length[1] = 0;
    handle image;
    if ((r = bs->load_image(0, self, (node *)buffer, 0, 0, &image))) return fail("Limine laden", r);
    r = bs->start_image(image, 0, 0);
    return fail("Limine kam zurueck", r);
}

status EFIAPI efi_main(handle self, system_table *table) {
    st = table; bs = table->boot;
    loaded_image *me; fs *volume; file *root;
    status r = bs->handle_protocol(self, &LOADED_IMAGE, (void **)&me); if (r) return fail("LoadedImage", r);
    if ((r = bs->handle_protocol(me->device, &SIMPLE_FS, (void **)&volume))) return fail("Dateisystem", r);
    if ((r = volume->open_volume(volume, &root))) return fail("Wurzel", r);
    line("Vorschaltprogramm");
    char slot; int probing;
    decide(root, &slot, &probing); // Fehler sind gemeldet; gestartet wird immer
    line(slot == 'a' ? "Platz a" : "Platz b");
#ifndef N4_PER_SLOT
    configure(root, slot);
    const c16 *limine = L"\\EFI\\BOOT\\LIMINE.EFI";
#else
    // Weg (d), nicht im Protokoll: je Platz ein Limine mit eigener limine.conf im selben Ordner; es wird keine Konfiguration geschrieben.
    const c16 *limine = slot == 'a' ? L"\\EFI\\zehos-a\\LIMINE.EFI" : L"\\EFI\\zehos-b\\LIMINE.EFI";
#endif
    root->close(root);
    if (probing) {
#ifndef N4_NO_FIRMWARE_WATCHDOG
        r = bs->watchdog(N4_SECONDS, 0x10000, 0, 0); if (r) fail("SetWatchdogTimer", r); else line("Firmware-Waechter gestellt");
#endif
#ifdef N4_TIMER
        // Limine schaltet den Firmware-Waechter ab. Ein eigener Zeitgeber unseres noch geladenen Programms laeuft bis ExitBootServices weiter.
        void *event;
        if ((r = bs->create_event(0x80000200, 8, expired, 0, &event)) || (r = bs->set_timer(event, 2, N4_SECONDS * 10000000ull))) fail("Zeitgeber", r);
        else line("Zeitgeber gestellt");
#endif
#ifdef N4_TCO
        tco();
#endif
    }
    return chain(self, me, limine);
}
