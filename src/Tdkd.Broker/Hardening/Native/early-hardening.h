// What the brokers of Linux and macOS do before the .NET runtime starts, apart from the calls that only one of the two
// systems has. Each of them includes this file once, after it defined
//
//   static void wipe(void *memory, size_t size);           overwrites memory in a way the compiler does not leave out
//   static const char *next_argument(size_t *position);    steps through the command line; NULL at the end
//
// It moves the values of the variables named with --key-env out of the environment and overwrites them there, so the runtime
// never sees a key and no process inherits one, and it removes every other variable that is not on the allowlist.
#include <errno.h>
#include <signal.h>
#include <string.h>
#include <strings.h>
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
static const char *const refused_prefixes[] = {"LD_", "DYLD_", "DOTNET_", "COMPlus_", "OPENSSL_", "SSL_", NULL};
static const char *const refused_names[] = {"SSLKEYLOGFILE", NULL};
static const char refused_suffix[] = "_PROXY";

static const char *key_variables[MAX_KEY_VARIABLES];
static int key_variable_count;
// The value of each key variable, or NULL when it is not set. They point into key_values.
static const char *key_variable_values[MAX_KEY_VARIABLES];
static char key_values[MAX_KEY_VALUES_SIZE];
static size_t key_values_size;
static int early_status;

static _Noreturn void stop(int exit_code, const char *message) {
  ssize_t ignored = write(STDERR_FILENO, message, strlen(message));
  (void)ignored;
  _exit(exit_code);
}

static _Noreturn void refuse(const char *message) { stop(EXIT_UNSAFE_ENVIRONMENT, message); }

// True when the first argument after the name of the program is this command.
static int command_is(const char *name) {
  size_t position = 0;
  next_argument(&position);
  const char *command = next_argument(&position);
  return command != NULL && strcmp(command, name) == 0;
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
  size_t position = 0;
  next_argument(&position);
  for (const char *argument; (argument = next_argument(&position)) != NULL;) {
    if (strcmp(argument, "--") == 0) return;
    if (strncmp(argument, key_variable_option, option) != 0) continue;
    if (argument[option] == '=' || argument[option] == ':') {
      add_key_variable(argument + option + 1);
    } else if (argument[option] == '\0') {
      argument = next_argument(&position);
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

// Keeps a copy of the value, whose size includes the zero at its end. When a variable is there twice, the first one counts,
// as for getenv.
static void store_key_value(int index, const char *value, size_t size) {
  if (key_variable_values[index] != NULL) return;
  if (size > sizeof(key_values) - key_values_size)
    refuse("tdkd-broker: the values of the variables named with --key-env are too long\n");
  key_variable_values[index] = memcpy(key_values + key_values_size, value, size);
  key_values_size += size;
}

// Copies the value of every key variable into memory of this file, overwrites it where the kernel put it, and takes the
// variable out of the environment. From here on, what the kernel shows to other processes as the environment of this one
// holds no key, and neither does a copy that the runtime makes of it.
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
    store_key_value(index, value, size);
    wipe(value, size);
  }
  *kept = NULL;
}

static void discard_key_values(void) {
  memset(key_variable_values, 0, sizeof(key_variable_values));
  wipe(key_values, key_values_size);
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

// Runs in the process that the user started. It stays in front of the shell until the daemon writes one byte, which says that
// it serves requests, and otherwise ends the way the daemon ended.
static _Noreturn void wait_for_daemon(pid_t daemon, int readiness) {
  // Suspending only this process would hand the terminal back to the shell while the daemon still asks for the passphrase.
  signal(SIGTSTP, SIG_IGN);

  unsigned char ready;
  ssize_t count;
  do {
    count = read(readiness, &ready, 1);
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

int tdkd_early_status(void) { return early_status; }

// The value of a variable named with --key-env, or NULL when it is not set. The caller copies it. It can be asked for more
// than once, because several bindings may share a variable.
const char *tdkd_key_variable(const char *name) {
  int index = key_variable_index(name);
  return index < 0 ? NULL : key_variable_values[index];
}

// Wipes the values. Called when every binding has its key, so that "lock" leaves no copy behind.
void tdkd_discard_key_variables(void) { discard_key_values(); }
