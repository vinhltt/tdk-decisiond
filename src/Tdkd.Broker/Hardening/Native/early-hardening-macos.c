// Linked into the macOS broker. Its constructor runs before the .NET runtime, in the only thread of the process. It
//   1. refuses debuggers and turns core dumps off;
//   2. moves the values of the variables named with --key-env out of the environment, and overwrites them there, so the
//      runtime never sees a key and no process inherits one;
//   3. removes every other environment variable that is not on the allowlist, before the runtime can act on one;
//   4. for "unlock", starts this program a second time as the daemon and hands it the key values through a pipe.
//
// The loader of the system has run before this code. It is the signature of the program that keeps foreign libraries out;
// the managed startup check asks the kernel about it.
//
// A second start and not a split of this process: the system libraries do not support a process that forked and did not
// start a program.
#include <fcntl.h>
#include <libproc.h>
#include <spawn.h>
#include <stdint.h>
#include <stdlib.h>
#include <string.h>
#include <sys/ptrace.h>
#include <sys/resource.h>
#include <sys/stat.h>
#include <unistd.h>

static size_t argument_count;
static const char *const *arguments;

static void wipe(void *memory, size_t size) { memset_s(memory, size, 0, size); }

static const char *next_argument(size_t *position) {
  return *position < argument_count ? arguments[(*position)++] : NULL;
}

#include "early-hardening.h"

// Tells the second start that it is the daemon. Whoever sets it by hand gets a broker that looks for two pipes and stops.
#define DAEMON_VARIABLE "TDKD_DAEMON"

// Where the daemon finds its ends of the pipes.
#define KEYS_DESCRIPTOR 3
#define READY_DESCRIPTOR 4
// Above both, so that no end is overwritten while the others are put in their places.
#define FIRST_FREE_DESCRIPTOR 10

#define MAX_DESCRIPTORS 1024

// Comes before each value in the pipe. The index counts the --key-env options, which both processes read alike. The size
// includes the zero at the end of the value.
struct key_header {
  uint32_t index;
  uint32_t size;
};

static int launcher_descriptor = -1;

static int write_all(int file, const void *bytes, size_t size) {
  for (size_t sent = 0; sent < size;) {
    ssize_t count = write(file, (const char *)bytes + sent, size - sent);
    if (count < 0 && errno != EINTR) return 0;
    if (count > 0) sent += (size_t)count;
  }
  return 1;
}

// Returns 1 when everything was read, 0 at the end of the input before the first byte, and -1 otherwise.
static int read_all(int file, void *bytes, size_t size) {
  for (size_t got = 0; got < size;) {
    ssize_t count = read(file, (char *)bytes + got, size - got);
    if (count < 0 && errno == EINTR) continue;
    if (count <= 0) return count == 0 && got == 0 ? 0 : -1;
    got += (size_t)count;
  }
  return 1;
}

static int open_pipe(int ends[2]) {
  int low[2];
  if (pipe(low) != 0) return 0;
  for (int end = 0; end < 2; end++) {
    ends[end] = fcntl(low[end], F_DUPFD_CLOEXEC, FIRST_FREE_DESCRIPTOR);
    close(low[end]);
  }
  return ends[0] >= 0 && ends[1] >= 0;
}

static int is_pipe(int file) {
  struct stat status;
  return fstat(file, &status) == 0 && S_ISFIFO(status.st_mode);
}

static void become_daemon(void) {
  static char value[MAX_KEY_VALUES_SIZE];
  if (!is_pipe(KEYS_DESCRIPTOR) || !is_pipe(READY_DESCRIPTOR))
    refuse("tdkd-broker: " DAEMON_VARIABLE " is set, but this is not the daemon. Remove the variable and try again\n");

  struct key_header header;
  int result;
  while ((result = read_all(KEYS_DESCRIPTOR, &header, sizeof(header))) == 1) {
    if (header.index >= (uint32_t)key_variable_count || header.size == 0 || header.size > sizeof(value) ||
        read_all(KEYS_DESCRIPTOR, value, header.size) != 1 || value[header.size - 1] != '\0')
      stop(EXIT_INTERNAL_ERROR, "tdkd-broker: the keys from the environment did not arrive\n");
    store_key_value((int)header.index, value, header.size);
    wipe(value, header.size);
  }
  if (result < 0) stop(EXIT_INTERNAL_ERROR, "tdkd-broker: the keys from the environment did not arrive\n");

  close(KEYS_DESCRIPTOR);
  fcntl(READY_DESCRIPTOR, F_SETFD, FD_CLOEXEC);
  launcher_descriptor = READY_DESCRIPTOR;
}

static void send_keys(int file) {
  // A daemon that ends early must not end this process before it can pass on why.
  signal(SIGPIPE, SIG_IGN);
  for (int index = 0; index < key_variable_count; index++) {
    const char *value = key_variable_values[index];
    if (value == NULL) continue;
    struct key_header header = {(uint32_t)index, (uint32_t)strlen(value) + 1};
    if (!write_all(file, &header, sizeof(header)) || !write_all(file, value, header.size)) return;
  }
}

// The daemon gets the cleaned environment, the standard streams and its two pipes, and nothing else that is open here. It
// stays in the process group of this process, so it still has the terminal for the passphrase prompt.
static int spawn_daemon(pid_t *daemon, int keys, int readiness) {
  static char marker[] = DAEMON_VARIABLE "=1";
  char path[PROC_PIDPATHINFO_MAXSIZE];
  if (proc_pidpath(getpid(), path, sizeof(path)) <= 0) return 0;

  size_t count = 0;
  while (environ[count]) count++;
  char **environment = calloc(count + 2, sizeof(*environment));
  if (environment == NULL) return 0;
  memcpy(environment, environ, count * sizeof(*environment));
  environment[count] = marker;

  posix_spawn_file_actions_t actions;
  posix_spawnattr_t attributes;
  if (posix_spawn_file_actions_init(&actions) != 0 || posix_spawnattr_init(&attributes) != 0) return 0;
  int error = posix_spawnattr_setflags(&attributes, POSIX_SPAWN_CLOEXEC_DEFAULT);
  for (int stream = 0; stream <= 2 && error == 0; stream++)
    error = fcntl(stream, F_GETFD) >= 0 ? posix_spawn_file_actions_addinherit_np(&actions, stream)
                                        : posix_spawn_file_actions_addopen(&actions, stream, "/dev/null", O_RDWR, 0);
  if (error == 0) error = posix_spawn_file_actions_adddup2(&actions, keys, KEYS_DESCRIPTOR);
  if (error == 0) error = posix_spawn_file_actions_adddup2(&actions, readiness, READY_DESCRIPTOR);
  if (error == 0) error = posix_spawn(daemon, path, &actions, &attributes, (char *const *)arguments, environment);
  return error == 0;
}

static _Noreturn void launch_daemon(void) {
  int keys[2], readiness[2];
  pid_t daemon;
  if (!open_pipe(keys) || !open_pipe(readiness) || !spawn_daemon(&daemon, keys[0], readiness[1]))
    stop(EXIT_INTERNAL_ERROR, "tdkd-broker: the daemon could not be started\n");

  close(keys[0]);
  close(readiness[1]);
  send_keys(keys[1]);
  close(keys[1]);
  discard_key_values();
  wait_for_daemon(daemon, readiness[0]);
}

// Priority 101 is the earliest a program may use, so this runs before the constructors of the runtime.
__attribute__((constructor(101))) static void tdkd_early(int count, const char *const *values) {
  if (protections_enabled) {
    // Neither is inherited by what this process starts, so the daemon does the same for itself.
    struct rlimit no_core = {0, 0};
    if (ptrace(PT_DENY_ATTACH, 0, 0, 0) == 0 && setrlimit(RLIMIT_CORE, &no_core) == 0)
      early_status |= STATUS_PROCESS_PROTECTED;
  }

  argument_count = (size_t)count;
  arguments = values;
  int is_daemon = getenv(DAEMON_VARIABLE) != NULL;

  // Also in the negative control: there, anyone can read the environment, which shows that no key is left in it.
  collect_key_variables();
  take_key_variables();
  unsetenv(DAEMON_VARIABLE);

  if (protections_enabled) {
    sanitize_environment();
    early_status |= STATUS_ENVIRONMENT_SANITIZED;
  }

  if (command_is("unlock")) {
    // The daemon must not keep a directory busy, and nothing it reads may depend on where the user happened to be.
    if (chdir("/") != 0) _exit(EXIT_INTERNAL_ERROR);
    if (!is_daemon) launch_daemon();
    discard_key_values();
    become_daemon();
  } else {
    // No other command loads a key.
    discard_key_values();
  }
}

// What an open descriptor leads to.
struct target {
  int is_known;
  uint32_t type;
  uint64_t first, second;
};

static struct target target_of(const struct proc_fdinfo *descriptor) {
  struct target target = {0, descriptor->proc_fdtype, 0, 0};
  if (descriptor->proc_fdtype == PROX_FDTYPE_PIPE) {
    // Pipes have no number of their own in fstat, so the kernel is asked for something that tells them apart.
    struct pipe_fdinfo info;
    if (proc_pidfdinfo(getpid(), descriptor->proc_fd, PROC_PIDFDPIPEINFO, &info, sizeof(info)) != (int)sizeof(info))
      return target;
    target.first = info.pipeinfo.pipe_handle;
  } else if (descriptor->proc_fdtype == PROX_FDTYPE_VNODE) {
    struct stat status;
    if (fstat(descriptor->proc_fd, &status) != 0) return target;
    target.first = (uint64_t)status.st_dev;
    target.second = (uint64_t)status.st_ino;
  } else {
    return target;
  }
  target.is_known = 1;
  return target;
}

static int is_same_target(const struct target *one, const struct target *other) {
  return one->is_known && other->is_known && one->type == other->type && one->first == other->first &&
         one->second == other->second;
}

// Points the standard streams at nothing, and every other descriptor of the same terminal, pipe or file as well. The console
// of the runtime writes through copies it made, and as long as one of them is open, a program that reads the output of unlock
// waits for its end.
static void replace_standard_streams(int nothing) {
  struct proc_fdinfo descriptors[MAX_DESCRIPTORS];
  struct target standard[3];
  memset(standard, 0, sizeof(standard));
  int size = proc_pidinfo(getpid(), PROC_PIDLISTFDS, 0, descriptors, sizeof(descriptors));
  int count = size <= 0 ? 0 : size / (int)sizeof(*descriptors);
  for (int index = 0; index < count; index++)
    if (descriptors[index].proc_fd <= 2) standard[descriptors[index].proc_fd] = target_of(&descriptors[index]);

  for (int index = 0; index < count; index++) {
    int descriptor = descriptors[index].proc_fd;
    if (descriptor <= 2 || descriptor == nothing) continue;
    struct target target = target_of(&descriptors[index]);
    if (is_same_target(&target, &standard[0]) || is_same_target(&target, &standard[1]) ||
        is_same_target(&target, &standard[2])) {
      dup2(nothing, descriptor);
      fcntl(descriptor, F_SETFD, FD_CLOEXEC);
    }
  }
  for (int stream = 0; stream <= 2; stream++) dup2(nothing, stream);
}

// Leaves the terminal's session, points the standard streams at nothing, and only then tells the launcher. In that order,
// because the launcher's exit may close the terminal, and that must not reach the daemon as a hang-up.
void tdkd_release_terminal(void) {
  if (launcher_descriptor < 0) return;

  // Cannot fail in a way that matters: the daemon is a child of the launcher, so it leads no process group.
  setsid();
  int nothing = open("/dev/null", O_RDWR | O_CLOEXEC);
  if (nothing >= 0) {
    replace_standard_streams(nothing);
    if (nothing > 2) close(nothing);
  }

  unsigned char ready = 1;
  write_all(launcher_descriptor, &ready, 1);
  close(launcher_descriptor);
  launcher_descriptor = -1;
}
