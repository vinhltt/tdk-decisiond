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
#include <signal.h>
#include <stddef.h>
#include <string.h>
#include <strings.h>
#include <sys/prctl.h>
#include <sys/resource.h>
#include <sys/wait.h>
#include <unistd.h>

extern char **environ;

#define EXIT_UNSAFE_ENVIRONMENT 65
#define EXIT_INTERNAL_ERROR 70
#define MAX_KEY_VARIABLES 32
#define MAX_KEY_VALUES_SIZE 65536

// Bits of tdkd_early_status(). The managed startup check refuses to run unless both protection bits are set.
#define STATUS_PROCESS_PROTECTED 1
#define STATUS_ENVIRONMENT_SANITIZED 2

// The SecurityControl configuration builds the negative control of the security tests: the same program without its
// protections. No release is built that way, and nothing at run time changes this constant.
#ifdef SECURITY_CONTROL
static const int protections_enabled = 0;
#else
static const int protections_enabled = 1;
#endif

static const char key_variable_option[] = "--key-env";

// The only variables the broker reads: where the user's files are, how to talk to the terminal, the socket a service
// manager listens on, and who called sudo. Keep this list equal to EnvironmentPolicy.AllowedNames.
static const char *const allowed_names[] = {
    "HOME", "USER", "LOGNAME", "LANG", "LC_ALL", "TERM", "TZ",
    "XDG_CONFIG_HOME", "XDG_DATA_HOME", "XDG_STATE_HOME", "XDG_RUNTIME_DIR",
    "NOTIFY_SOCKET", "SUDO_UID", NULL,
};

// A key may come from a variable named with --key-env, but never from one of these: each changes what code the process
// loads or where its traffic goes. The allowlist is refused as well, because those variables stay in the environment. Keep
// both lists equal to EnvironmentPolicy.
static const char *const refused_prefixes[] = {"LD_", "DOTNET_", "COMPlus_", "OPENSSL_", "SSL_", NULL};
static const char *const refused_names[] = {"SSLKEYLOGFILE", NULL};
static const char refused_suffix[] = "_PROXY";

static char command_line[65536];
static size_t command_line_length;
static const char *key_variables[MAX_KEY_VARIABLES];
static int key_variable_count;
// The value of each key variable, or NULL when it is not set. They point into key_values.
static const char *key_variable_values[MAX_KEY_VARIABLES];
static char key_values[MAX_KEY_VALUES_SIZE];
static size_t key_values_size;
static int early_status;
static int launcher_descriptor = -1;

static void refuse(const char *message) {
  ssize_t ignored = write(STDERR_FILENO, message, strlen(message));
  (void)ignored;
  _exit(EXIT_UNSAFE_ENVIRONMENT);
}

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

// Returns the argument after "argument", or the first one when it is NULL; NULL at the end.
static const char *next_argument(const char *argument) {
  const char *next = argument == NULL ? command_line : argument + strlen(argument) + 1;
  return next < command_line + command_line_length ? next : NULL;
}

static int name_is_refused(const char *name) {
  size_t length = strlen(name);
  if (length == 0 || strchr(name, '=') != NULL) return 1;
  for (const char *const *allowed = allowed_names; *allowed; allowed++)
    if (strcmp(name, *allowed) == 0) return 1;
  for (const char *const *prefix = refused_prefixes; *prefix; prefix++)
    if (strncasecmp(name, *prefix, strlen(*prefix)) == 0) return 1;
  for (const char *const *refused = refused_names; *refused; refused++)
    if (strcasecmp(name, *refused) == 0) return 1;
  size_t suffix = sizeof(refused_suffix) - 1;
  return length >= suffix && strcasecmp(name + length - suffix, refused_suffix) == 0;
}

static void add_key_variable(const char *name) {
  // Neither can be the name of a variable, but the second one can be a key. Keep the text equal to
  // EnvironmentPolicy.PastedKeyAdvice.
  if (protections_enabled && (*name == '\0' || strchr(name, '=') != NULL))
    refuse("tdkd-broker: --key-env takes the name of an environment variable, and there is no variable of the name that was "
           "given. It is not repeated here. If it was a key, it may be in the history of your shell now: remove it from "
           "there, and replace the key at its provider\n");
  if (protections_enabled && name_is_refused(name))
    refuse("tdkd-broker: --key-env names a variable no key may come from; loader, runtime, TLS and proxy settings, and "
           "the variables the broker reads itself, are refused\n");
  if (key_variable_count == MAX_KEY_VARIABLES) refuse("tdkd-broker: too many --key-env options\n");
  key_variables[key_variable_count++] = name;
}

// Accepts the three spellings the command line parser accepts: "--key-env NAME", "--key-env=NAME" and "--key-env:NAME".
static void collect_key_variables(void) {
  size_t option = sizeof(key_variable_option) - 1;
  for (const char *argument = next_argument(next_argument(NULL)); argument; argument = next_argument(argument)) {
    if (strcmp(argument, "--") == 0) return;
    if (strncmp(argument, key_variable_option, option) != 0) continue;
    if (argument[option] == '=' || argument[option] == ':') {
      add_key_variable(argument + option + 1);
    } else if (argument[option] == '\0') {
      argument = next_argument(argument);
      if (argument == NULL) return;
      add_key_variable(argument);
    }
  }
}

static int entry_has_name(const char *entry, const char *name) {
  size_t length = strlen(name);
  return strncmp(entry, name, length) == 0 && entry[length] == '=';
}

static int key_variable_index(const char *name) {
  for (int index = 0; index < key_variable_count; index++)
    if (strcmp(key_variables[index], name) == 0) return index;
  return -1;
}

static int key_variable_index_of_entry(const char *entry) {
  for (int index = 0; index < key_variable_count; index++)
    if (entry_has_name(entry, key_variables[index])) return index;
  return -1;
}

// Copies the value of every key variable into memory of this file, overwrites it where the kernel put it, and takes the
// variable out of the environment. From here on /proc/PID/environ holds no key, and neither does a copy that the runtime
// makes of the environment. When a variable is there twice, the first one counts, as for getenv.
static void take_key_variables(void) {
  if (environ == NULL) return;
  char **kept = environ;
  for (char **entry = environ; *entry; entry++) {
    int index = key_variable_index_of_entry(*entry);
    if (index < 0) {
      *kept++ = *entry;
      continue;
    }

    char *value = *entry + strlen(key_variables[index]) + 1;
    size_t size = strlen(value) + 1;
    if (key_variable_values[index] == NULL) {
      if (size > sizeof(key_values) - key_values_size)
        refuse("tdkd-broker: the values of the variables named with --key-env are too long\n");
      key_variable_values[index] = memcpy(key_values + key_values_size, value, size);
      key_values_size += size;
    }
    explicit_bzero(value, size);
  }
  *kept = NULL;
}

static void discard_key_values(void) {
  memset(key_variable_values, 0, sizeof(key_variable_values));
  explicit_bzero(key_values, key_values_size);
  key_values_size = 0;
}

static int entry_is_allowed(const char *entry) {
  for (const char *const *name = allowed_names; *name; name++)
    if (entry_has_name(entry, *name)) return 1;
  return 0;
}

static void sanitize_environment(void) {
  if (environ == NULL) return;
  char **kept = environ;
  for (char **entry = environ; *entry; entry++)
    if (entry_is_allowed(*entry)) *kept++ = *entry;
  *kept = NULL;
}

// The process that the user started stays in front of the shell until the daemon is ready, then ends with the daemon's
// verdict. It never opens the vault, and it wipes the key values it shares with the daemon right after the split, because
// it stays for as long as the user takes to type the passphrase. The daemon is the child: it still has the terminal for the
// passphrase prompt, and it can leave the terminal's session later because it does not lead a process group.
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
  // Suspending only this process would hand the terminal back to the shell while the daemon still asks for the passphrase.
  signal(SIGTSTP, SIG_IGN);

  unsigned char ready;
  ssize_t count;
  do {
    count = read(ends[0], &ready, 1);
  } while (count < 0 && errno == EINTR);
  if (count == 1) _exit(0);

  // The daemon ended before it was ready: pass on why.
  int status;
  pid_t ended;
  do {
    ended = waitpid(daemon, &status, 0);
  } while (ended < 0 && errno == EINTR);
  if (ended == daemon && WIFEXITED(status)) _exit(WEXITSTATUS(status));
  if (ended == daemon && WIFSIGNALED(status)) _exit(128 + WTERMSIG(status));
  _exit(EXIT_INTERNAL_ERROR);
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

  const char *command = next_argument(next_argument(NULL));
  if (command != NULL && strcmp(command, "unlock") == 0) {
    // The daemon must not keep a directory busy, and nothing it reads may depend on where the user happened to be.
    if (chdir("/") != 0) _exit(EXIT_INTERNAL_ERROR);
    start_launcher();
  } else {
    // No other command loads a key.
    discard_key_values();
  }
}

int tdkd_early_status(void) { return early_status; }

// The value of a variable named with --key-env, or NULL when it is not set. The caller copies it. It can be asked for more
// than once, because several bindings may share a variable.
const char *tdkd_key_variable(const char *name) {
  int index = key_variable_index(name);
  return index < 0 ? NULL : key_variable_values[index];
}

// Wipes the values. Called when every binding has its key, so that "lock" leaves no copy behind.
void tdkd_discard_key_variables(void) { discard_key_values(); }

// The descriptor the daemon writes one byte to when it serves requests, or -1 when nobody waits for it.
int tdkd_launcher_descriptor(void) { return launcher_descriptor; }
