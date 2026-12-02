/* ZehOS-Plattformschicht fuer ClassiCube nativ (N5-F), BSD-3-Clause wie ClassiCube, Copyright (c) 2014 - 2024,
   UnknownShadow200. Abgeleitet von experiments/ClassiCube.Wasi/platform/Platform_ZehOS.c (Wasm) und
   src/Platform_Posix.c: ein Faden, keine Prozesse, Dateien und Sockets ueber POSIX (musl, Linux-ABI von ZehOS).
   Paketdateien liegen unter /usr/share/classicube und sind nur lesbar. Mit capability=storage haengt der Kernel den
   App-Speicher als /save ein (N5-B, derselbe Ordner wie bei der Wasm-Fassung); Welten (maps/) und options.txt landen
   dort, alte Wasm-Speicherstaende werden also gelesen. TCP nur mit capability=net (N5-A). */
#define CC_NO_UPDATER
#define CC_NO_DYNLIB
#define CC_NO_THREADING
#define CC_NO_ENCRYPTION
#define CC_NO_OPEN
#define CC_NO_CRASHHANDLER

#include "Stream.h"
#include "ExtMath.h"
#include "SystemFonts.h"
#include "Funcs.h"
#include "Window.h"
#include "Utils.h"
#include "Errors.h"
#include "PackedCol.h"

#include <errno.h>
#include <time.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>
#include <dirent.h>
#include <fcntl.h>
#include <poll.h>
#include <netdb.h>
#include <arpa/inet.h>
#include <netinet/in.h>
#include <sys/socket.h>
#include <sys/stat.h>
#include <sys/time.h>
#include <stdio.h>

const cc_result ReturnCode_FileShareViolation = 1000000000;
const cc_result ReturnCode_FileNotFound     = ENOENT;
const cc_result ReturnCode_PathNotFound     = 99999;
const cc_result ReturnCode_DirectoryExists  = EEXIST;
const cc_result ReturnCode_SocketInProgess  = EINPROGRESS;
const cc_result ReturnCode_SocketWouldBlock = EWOULDBLOCK;
const cc_result ReturnCode_SocketDropped    = EPIPE;

const char* Platform_AppNameSuffix = " ZehOS";
cc_uint8 Platform_Flags = PLAT_FLAG_SINGLE_PROCESS | PLAT_FLAG_APP_EXIT;
cc_bool  Platform_ReadonlyFilesystem;
#include "_PlatformBase.h"

/* Paketinhalt (texpacks/default.zip, options-default.txt); ClassiCube oeffnet alles relativ zum Arbeitsordner. */
#define PACKAGE_DIR "/usr/share/classicube"

/*########################################################################################################################*
*-----------------------------------------------------Main entrypoint-----------------------------------------------------*
*#########################################################################################################################*/
#include "main_impl.h"

int main(int argc, char** argv) {
	/* Das Menue startet ohne Argumente: dann der Launcher (Singleplayer, Direct connect); er uebergibt die
	   Spielargumente ueber Process_StartGame2, der zweite RunProgram-Durchlauf startet das Spiel. */
	cc_result res;
	SetupProgram(argc, argv);

	do {
		res = RunProgram(argc, argv);
	} while (Window_Main.Exists);

	Window_Free();
	Process_Exit(res);
	return res;
}


/*########################################################################################################################*
*------------------------------------------------------Logging/Time-------------------------------------------------------*
*#########################################################################################################################*/
void Platform_Log(const char* msg, int len) {
	fwrite(msg, 1, len, stdout);
	fputc('\n', stdout);
}

TimeMS DateTime_CurrentUTC(void) {
	struct timeval cur;
	gettimeofday(&cur, NULL);
	return (cc_uint64)cur.tv_sec + UNIX_EPOCH_SECONDS;
}

void DateTime_CurrentLocal(struct cc_datetime* t) {
	struct timeval cur;
	struct tm loc_time;
	gettimeofday(&cur, NULL);
	/* ZehOS kennt keine Zeitzone; die Ortszeit ist UTC. */
	gmtime_r(&cur.tv_sec, &loc_time);

	t->year   = loc_time.tm_year + 1900;
	t->month  = loc_time.tm_mon  + 1;
	t->day    = loc_time.tm_mday;
	t->hour   = loc_time.tm_hour;
	t->minute = loc_time.tm_min;
	t->second = loc_time.tm_sec;
}


/*########################################################################################################################*
*--------------------------------------------------------Stopwatch--------------------------------------------------------*
*#########################################################################################################################*/
cc_uint64 Stopwatch_Measure(void) {
	struct timespec cur;
	clock_gettime(CLOCK_MONOTONIC, &cur);
	return (cc_uint64)cur.tv_sec * 1000000ULL + cur.tv_nsec / 1000;
}

cc_uint64 Stopwatch_ElapsedMicroseconds(cc_uint64 beg, cc_uint64 end) {
	if (end < beg) return 0;
	return end - beg;
}


/*########################################################################################################################*
*-----------------------------------------------------Directory/File------------------------------------------------------*
*#########################################################################################################################*/
/* Nur Welten und Optionen wandern nach /save; alles andere bleibt im (nur lesbaren) Paketordner. Gleiche Abbildung
   wie die Wasm-Fassung, damit beide Fassungen denselben App-Speicher lesen und schreiben. */
#define SAVE_PREFIX "/save/"
static cc_bool saveAvailable;

static cc_bool DetectSave(void) {
	struct stat sb;
	return stat("/save", &sb) == 0 && S_ISDIR(sb.st_mode);
}

static cc_bool IsSaveTarget(const cc_string* path) {
	static const cc_string maps = String_FromConst("maps/");
	return String_CaselessEqualsConst(path, "options.txt") || String_CaselessEqualsConst(path, "maps")
		|| String_CaselessStarts(path, &maps);
}

static cc_bool IsSavePath(const char* path) {
	return !strncmp(path, SAVE_PREFIX, sizeof(SAVE_PREFIX) - 1);
}

void Platform_EncodePath(cc_filepath* dst, const cc_string* path) {
	char* str = dst->buffer;
	if (saveAvailable && IsSaveTarget(path)) {
		Mem_Copy(str, SAVE_PREFIX, sizeof(SAVE_PREFIX) - 1);
		str += sizeof(SAVE_PREFIX) - 1;
	}
	String_EncodeUtf8(str, path);
}

void Platform_DecodePath(cc_string* dst, const cc_filepath* path) {
	const char* str = path->buffer;
	String_AppendUtf8(dst, str, String_Length(str));
}

void Directory_GetCachePath(cc_string* path) { }

/* Der Paketordner ist nur lesbar. ClassiCube legt beim Start Ordner fuer spaetere Schreibzugriffe an (maps,
   texturecache, audio) und zeigte dafuer rote Warnungen; die Schreibzugriffe selbst melden ihren eigenen Fehler.
   Nur unter /save entsteht der Ordner wirklich. */
cc_result Directory_Create2(const cc_filepath* path) {
	if (!IsSavePath(path->buffer)) return EEXIST;
	return mkdir(path->buffer, 0755) == -1 ? errno : 0;
}

int File_Exists(const cc_filepath* path) {
	struct stat sb;
	return stat(path->buffer, &sb) == 0 && S_ISREG(sb.st_mode);
}

cc_result Directory_Enum(const cc_string* dirPath, void* obj, Directory_EnumCallback callback) {
	cc_string path; char pathBuffer[FILENAME_SIZE];
	cc_filepath str;
	DIR* dirPtr;
	struct dirent* entry;
	char* src;
	cc_result res;

	Platform_EncodePath(&str, dirPath);
	dirPtr = opendir(str.buffer);
	if (!dirPtr) return errno;

	/* readdir laesst errno am Ende unveraendert; deshalb vor jedem Aufruf zuruecksetzen. */
	errno = 0;
	String_InitArray(path, pathBuffer);

	while ((entry = readdir(dirPtr))) {
		src = entry->d_name;
		if (src[0] == '.' && (src[1] == '\0' || (src[1] == '.' && src[2] == '\0'))) continue;

		path.length = 0;
		String_Format1(&path, "%s/", dirPath);
		String_AppendUtf8(&path, src, String_Length(src));
		callback(&path, obj, entry->d_type == DT_DIR);
		errno = 0;
	}

	res = errno;
	closedir(dirPtr);
	return res;
}

static cc_result File_Do(cc_file* file, const char* path, int mode) {
	*file = open(path, mode | O_CLOEXEC, 0644);
	return *file == -1 ? errno : 0;
}

cc_result File_Open(cc_file* file, const cc_filepath* path) {
	return File_Do(file, path->buffer, O_RDONLY);
}
cc_result File_Create(cc_file* file, const cc_filepath* path) {
	return File_Do(file, path->buffer, O_RDWR | O_CREAT | O_TRUNC);
}
cc_result File_OpenOrCreate(cc_file* file, const cc_filepath* path) {
	return File_Do(file, path->buffer, O_RDWR | O_CREAT);
}

cc_result File_Read(cc_file file, void* data, cc_uint32 count, cc_uint32* bytesRead) {
	ssize_t res = read(file, data, count);
	if (res == -1) { *bytesRead = 0; return errno; }
	*bytesRead = (cc_uint32)res; return 0;
}

cc_result File_Write(cc_file file, const void* data, cc_uint32 count, cc_uint32* bytesWrote) {
	ssize_t res = write(file, data, count);
	if (res == -1) { *bytesWrote = 0; return errno; }
	*bytesWrote = (cc_uint32)res; return 0;
}

cc_result File_Close(cc_file file) {
	return close(file) == -1 ? errno : 0;
}

cc_result File_Seek(cc_file file, int offset, int seekType) {
	static cc_uint8 modes[3] = { SEEK_SET, SEEK_CUR, SEEK_END };
	return lseek(file, offset, modes[seekType]) == -1 ? errno : 0;
}

cc_result File_Position(cc_file file, cc_uint32* pos) {
	off_t res = lseek(file, 0, SEEK_CUR);
	if (res == -1) { *pos = 0; return errno; }
	*pos = (cc_uint32)res; return 0;
}

cc_result File_Length(cc_file file, cc_uint32* len) {
	struct stat st;
	if (fstat(file, &st) == -1) { *len = -1; return errno; }
	*len = (cc_uint32)st.st_size; return 0;
}


/*########################################################################################################################*
*---------------------------------------------------------Socket----------------------------------------------------------*
*#########################################################################################################################*/
/* Nur IPv4: Der ZehOS-Netzstapel und die Namensaufloesung (127.0.0.53, N5-A) kennen kein IPv6. */
static char sockaddr_size_check[sizeof(struct sockaddr_in) < CC_SOCKETADDR_MAXSIZE ? 1 : -1];

cc_bool SockAddr_ToString(const cc_sockaddr* addr, cc_string* dst) {
	struct sockaddr_in* addr4 = (struct sockaddr_in*)addr->data;

	if (addr4->sin_family == AF_INET)
		return IPv4_ToString(&addr4->sin_addr, &addr4->sin_port, dst);
	return false;
}

static cc_bool ParseIPv4(const cc_string* ip, int port, cc_sockaddr* dst) {
	struct sockaddr_in* addr4 = (struct sockaddr_in*)dst->data;
	cc_uint32 ip_addr = 0;
	if (!ParseIPv4Address(ip, &ip_addr)) return false;

	Mem_Set(addr4, 0, sizeof(*addr4));
	addr4->sin_addr.s_addr = ip_addr;
	addr4->sin_family      = AF_INET;
	addr4->sin_port        = SockAddr_EncodePort(port);

	dst->size = sizeof(*addr4);
	return true;
}

static cc_bool ParseIPv6(const char* ip, int port, cc_sockaddr* dst) { return false; }

static cc_result ParseHost(const char* host, int port, cc_sockaddr* addrs, int* numValidAddrs) {
	char portRaw[32]; cc_string portStr;
	struct addrinfo hints = { 0 };
	struct addrinfo* result;
	struct addrinfo* cur;
	int res, i = 0;

	hints.ai_family   = AF_INET;
	hints.ai_socktype = SOCK_STREAM;
	hints.ai_protocol = IPPROTO_TCP;

	String_InitArray(portStr,  portRaw);
	String_AppendInt(&portStr, port);
	portRaw[portStr.length] = '\0';

	/* Blockiert bis zur Antwort des Kerneldienstes; ClassiCube loest nur beim Verbinden auf. */
	res = getaddrinfo(host, portRaw, &hints, &result);
	if (res == EAI_AGAIN || res == EAI_NONAME) return SOCK_ERR_UNKNOWN_HOST;
	if (res) return ERR_INVALID_ARGUMENT;

	for (cur = result; cur && i < SOCKET_MAX_ADDRS; cur = cur->ai_next)
	{
		if (cur->ai_family != AF_INET) continue;
		SocketAddr_Set(&addrs[i], cur->ai_addr, cur->ai_addrlen); i++;
	}

	freeaddrinfo(result);
	*numValidAddrs = i;
	return i == 0 ? ERR_INVALID_ARGUMENT : 0;
}

cc_result Socket_Create(cc_socket* s, cc_sockaddr* addr) {
	struct sockaddr* raw = (struct sockaddr*)addr->data;
	int fd = socket(raw->sa_family, SOCK_STREAM | SOCK_CLOEXEC, IPPROTO_TCP);

	*s = fd;
	return fd == -1 ? errno : 0;
}

cc_result Socket_SetNonBlocking(cc_socket s, cc_bool nonblocking) {
	int flags = fcntl(s, F_GETFL, 0);
	if (flags == -1) return errno;

	flags = nonblocking ? (flags | O_NONBLOCK) : (flags & ~O_NONBLOCK);
	return fcntl(s, F_SETFL, flags) == -1 ? errno : 0;
}

void Socket_Close(cc_socket s) {
	if (s < 0) return;
	shutdown(s, SHUT_RDWR);
	close(s);
}

cc_result Socket_Connect(cc_socket s, const void* addr, int addrSize) {
	int res = connect(s, (const struct sockaddr*)addr, addrSize);
	return res == -1 ? errno : 0;
}

cc_result Socket_Read(cc_socket s, cc_uint8* data, cc_uint32 count, cc_uint32* modified) {
	ssize_t recvCount;
	*modified = 0;
	if (!count) return 0;

	recvCount = recv(s, data, count, 0);
	if (recvCount == -1) return errno;
	/* EOF: ClassiCube werte 0 Bytes erst nach 30 s Stille als Abbruch; ein beendeter Server soll sofort zaehlen
	   (wie die Wasm-Fassung). */
	if (recvCount == 0) return ReturnCode_SocketDropped;
	*modified = (cc_uint32)recvCount; return 0;
}

cc_result Socket_Write(cc_socket s, const cc_uint8* data, cc_uint32 count, cc_uint32* modified) {
	/* MSG_NOSIGNAL: ein geschlossener Server soll EPIPE liefern, kein SIGPIPE, das den Prozess beendet. */
	ssize_t sentCount = send(s, data, count, MSG_NOSIGNAL);
	if (sentCount != -1) { *modified = (cc_uint32)sentCount; return 0; }
	*modified = 0; return errno;
}

cc_result Socket_Poll(cc_socket s, int timeoutMS, int mode, cc_bool* success) {
	struct pollfd pfd;
	int flags, error;
	socklen_t length = sizeof(error);

	pfd.fd      = s;
	pfd.events  = mode == SOCKET_POLL_READ ? POLLIN : POLLOUT;
	pfd.revents = 0;
	if (poll(&pfd, 1, timeoutMS) == -1) { *success = false; return errno; }

	/* Gescheitertes nichtblockierendes connect: POLLERR, der Grund steht in SO_ERROR (ECONNREFUSED, EACCES ohne
	   capability=net). Server.c prueft beim Aufbau nur "schreibbar"; ohne diese Abfrage scheiterte erst das Senden
	   des Logins mit einem weniger genauen Fehler. */
	if (mode == SOCKET_POLL_WRITE && (pfd.revents & (POLLERR | POLLHUP))) {
		*success = false;
		if (getsockopt(s, SOL_SOCKET, SO_ERROR, &error, &length) == -1) return errno;
		return error ? error : ECONNREFUSED;
	}

	/* wie select: ein geschlossenes Socket zaehlt als lesbar */
	flags    = mode == SOCKET_POLL_READ ? (POLLIN | POLLHUP) : POLLOUT;
	*success = (pfd.revents & flags) != 0;
	return 0;
}


/*########################################################################################################################*
*--------------------------------------------------------Threading--------------------------------------------------------*
*#########################################################################################################################*/
void Thread_Sleep(cc_uint32 milliseconds) {
	struct timespec ts;
	ts.tv_sec  = milliseconds / 1000;
	ts.tv_nsec = (long)(milliseconds % 1000) * 1000000L;
	while (nanosleep(&ts, &ts) == -1 && errno == EINTR) { }
}


/*########################################################################################################################*
*-----------------------------------------------------Process/Module------------------------------------------------------*
*#########################################################################################################################*/
cc_result Process_StartGame2(const cc_string* args, int numArgs) {
	return SetGameArgs(args, numArgs);
}

void Process_Exit(cc_result code) { exit(code); }


/*########################################################################################################################*
*--------------------------------------------------------Platform---------------------------------------------------------*
*#########################################################################################################################*/
void Platform_Free(void) { }

#ifdef ZEHOS_MEMORY_PROBE
/* Nur Testfassung (build.sh, TEST=1): Hoechstwerte von VmRSS und VmSize aus /proc/self/status fuer die Angabe
   memory-mib im Manifest. Der Kernel fuehrt VmHWM nur als aktuellen Wert, deshalb tastet Window_ProcessEvents
   hoechstens einmal je Sekunde ab; beim Ende (atexit, auch nach Schliessen des Fensters) eine Zeile auf stdout,
   die bei Menuestarts als LINUXRUN OUT im seriellen Protokoll steht. Platform_Free ruft der Kern nicht auf. */
static long memPeakRss, memPeakSize;
static cc_uint64 memLastSample;

static void Memory_Read(void) {
	char line[128];
	long value;
	FILE* file = fopen("/proc/self/status", "r");
	if (!file) return;
	while (fgets(line, sizeof(line), file)) {
		if (sscanf(line, "VmRSS: %ld", &value) == 1 && value > memPeakRss) memPeakRss = value;
		else if (sscanf(line, "VmSize: %ld", &value) == 1 && value > memPeakSize) memPeakSize = value;
	}
	fclose(file);
}

void ZehOS_SampleMemory(void) {
	cc_uint64 now = Stopwatch_Measure();
	if (memLastSample && Stopwatch_ElapsedMicroseconds(memLastSample, now) < 1000000) return;
	memLastSample = now;
	Memory_Read();
}

static void Memory_Report(void) {
	Memory_Read();
	printf("ZEHOS_MEM peak VmRSS=%ld kB VmSize=%ld kB\n", memPeakRss, memPeakSize);
	fflush(stdout);
}
#endif

cc_bool Platform_DescribeError(cc_result res, cc_string* dst) {
	const char* msg;
	if (res >= 1000) return false;

	msg = strerror((int)res);
	if (!msg) return false;
	String_AppendUtf8(dst, msg, String_Length(msg));
	return true;
}

void Platform_Init(void) {
	saveAvailable = DetectSave();
	/* Die Kennung steuert in ClassiCube nur Chatprotokolle und Texturcache, nicht Welten und Optionen. Beide gehoeren
	   nicht in die Quote von /save; sie bleiben deshalb auch mit App-Speicher aus. */
	Platform_ReadonlyFilesystem = true;
#ifdef ZEHOS_MEMORY_PROBE
	atexit(Memory_Report);
#endif
}


/*########################################################################################################################*
*-----------------------------------------------------Configuration-------------------------------------------------------*
*#########################################################################################################################*/
int Platform_GetCommandLineArgs(int argc, STRING_REF char** argv, cc_string* args) {
	int i, count;
	argc--; argv++; /* Programmname ueberspringen */
	if (gameHasArgs) return GetGameArgs(args);

	count = min(argc, GAME_MAX_CMDARGS);
	for (i = 0; i < count; i++)
	{
		args[i] = String_FromReadonly(argv[i]);
	}
	return count;
}

/* Relative Pfade (texpacks/, options-default.txt) zeigen in den Paketordner, egal aus welchem Ordner gestartet. */
cc_result Platform_SetDefaultCurrentDirectory(void) {
	return chdir(PACKAGE_DIR) == -1 ? errno : 0;
}
