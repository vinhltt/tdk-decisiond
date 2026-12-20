// Linked into the static Linux broker. Its constructor runs before the .NET runtime and before any OpenSSL code, in the
// only thread of the process. It
//   1. makes the process non-dumpable and turns core dumps off, so no other process of the same user can read its memory;
//   2. moves the values of the variables named with --key-env out of the environment, and overwrites them there, so the
//      runtime never sees a key and no process inherits one;
//   3. removes every other environment variable that is not on the allowlist, before the runtime or OpenSSL can act on one;
//   4. for "unlock", splits off the process that becomes the daemon, so the daemon is never a process that was exec'ed
//      with keys on its command line or handed keys over a socket.
//
// The program is fully static: there is no dynamic loader, so nothing can replace the libc functions called here.
#define _GNU_SOURCE
#include <errno.h>
#include <fcntl.h>
#include <string.h>
#include <sys/prctl.h>
#include <sys/resource.h>
#include <unistd.h>

static char command_line[65536];
static size_t command_line_length;

static void wipe(void *memory, size_t size) { explicit_bzero(memory, size); }

static const char *next_argument(size_t *position) {
  if (*position >= command_line_length) return NULL;
  const char *argument = command_line + *position;
  *position += strlen(argument) + 1;
  return argument;
}

#include "early-hardening.h"

static int launcher_descriptor = -1;

// A constructor gets no arguments from musl, so the command line comes from the kernel. The file stays readable after the
// process became non-dumpable. When it cannot be read in full, the broker behaves as if no option was given.
static void read_command_line(void) {
  int file = open("/proc/self/cmdline", O_RDONLY | O_CLOEXEC);
  if (file < 0) return;

  size_t length = 0;
  for (;;) {
    ssize_t count = read(file, command_line + length, sizeof(command_line) - length);
    if (count < 0 && errno == EINTR) continue;
    if (count <= 0) break;
    length += (size_t)count;
    if (length == sizeof(command_line)) {
      length = 0;
      break;
    }
  }
  close(file);

  if (length > 0 && command_line[length - 1] == '\0') command_line_length = length;
}

// Splits off the daemon. The process that the user started never opens the vault, and it wipes the key values it shares with
// the daemon right after the split, because it stays for as long as the user takes to type the passphrase. The daemon is the
// child: it still has the terminal for the passphrase prompt, and it can leave the terminal's session later because it does
// not lead a process group.
static void start_launcher(void) {
  int ends[2];
  if (pipe2(ends, O_CLOEXEC) != 0) return;

  pid_t daemon = fork();
  if (daemon < 0) {
    close(ends[0]);
    close(ends[1]);
    return;
  }

  if (daemon == 0) {
    close(ends[0]);
    launcher_descriptor = ends[1];
    return;
  }

  discard_key_values();
  close(ends[1]);
  wait_for_daemon(daemon, ends[0]);
}

// Priority 101 is the earliest a program may use, so this runs before the constructors of the runtime and of OpenSSL.
__attribute__((constructor(101))) static void tdkd_early(void) {
  if (protections_enabled) {
    // First, because until this call another process of the same user can read the environment and the memory.
    struct rlimit no_core = {0, 0};
    if (prctl(PR_SET_DUMPABLE, 0, 0, 0, 0) == 0 && setrlimit(RLIMIT_CORE, &no_core) == 0)
      early_status |= STATUS_PROCESS_PROTECTED;
  }

  read_command_line();

  // Also in the negative control: there, anyone can read the environment, which shows that no key is left in it.
  collect_key_variables();
  take_key_variables();

  if (protections_enabled) {
    sanitize_environment();
    early_status |= STATUS_ENVIRONMENT_SANITIZED;
  }

  if (command_is("unlock")) {
    // The daemon must not keep a directory busy, and nothing it reads may depend on where the user happened to be.
    if (chdir("/") != 0) _exit(EXIT_INTERNAL_ERROR);
    start_launcher();
  } else {
    // No other command loads a key.
    discard_key_values();
  }
}

// The descriptor the daemon writes one byte to when it serves requests, or -1 when nobody waits for it.
int tdkd_launcher_descriptor(void) { return launcher_descriptor; }
