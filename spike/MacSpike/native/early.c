// Constructor of the experiment program. It runs before main, and so before the .NET runtime. Options on the command line
// switch single steps off:
//   --no-deny            do not call ptrace(PT_DENY_ATTACH)
//   --no-rlimit          leave the core dump limit alone
//   --no-sanitize        keep the whole environment
//   --no-scrub           leave the value of the key variable where the kernel put it
//   --key-env=NAME       variable that holds the key
//   --launch=fork|spawn  split off the daemon, by fork alone or by starting this program again
//   --deny-parent-only   after fork, the child does not call PT_DENY_ATTACH again
#include <crt_externs.h>
#include <errno.h>
#include <fcntl.h>
#include <libproc.h>
#include <pthread.h>
#include <signal.h>
#include <spawn.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/ptrace.h>
#include <sys/resource.h>
#include <sys/stat.h>
#include <sys/time.h>
#include <sys/wait.h>
#include <time.h>
#include <unistd.h>

#define STAGE_VARIABLE "MACSPIKE_STAGE"
#define KEY_DESCRIPTOR 3
#define READY_DESCRIPTOR 4

static const char *const allowed_names[] = {"HOME", "USER", "LOGNAME", "LANG", "LC_ALL", "TERM", "TZ", NULL};

static char key_value[8192];
static size_t key_size;
static int launcher_descriptor = -1;
static int deny_result = -2;
static int core_limit_result = -2;
static int threaded_at_start = -1;
static int variables_at_start;
static int64_t microseconds_since_start = -1;
static int stage;  // 0: single process, 1: daemon after fork, 2: daemon after spawn

static int has_option(int argc, const char **argv, const char *option) {
  for (int index = 1; index < argc; index++)
    if (strcmp(argv[index], option) == 0) return 1;
  return 0;
}

static const char *option_value(int argc, const char **argv, const char *prefix) {
  size_t length = strlen(prefix);
  for (int index = 1; index < argc; index++)
    if (strncmp(argv[index], prefix, length) == 0) return argv[index] + length;
  return NULL;
}

static int entry_has_name(const char *entry, const char *name) {
  size_t length = strlen(name);
  return strncmp(entry, name, length) == 0 && entry[length] == '=';
}

static int64_t age_of_process(void) {
  struct proc_bsdinfo info;
  struct timeval now;
  if (proc_pidinfo(getpid(), PROC_PIDTBSDINFO, 0, &info, sizeof info) != (int)sizeof info) return -1;
  gettimeofday(&now, NULL);
  return ((int64_t)now.tv_sec - (int64_t)info.pbi_start_tvsec) * 1000000 + now.tv_usec - (int64_t)info.pbi_start_tvusec;
}

static void protect(int deny, int core_limit) {
  if (deny) deny_result = ptrace(PT_DENY_ATTACH, 0, 0, 0) == 0 ? 0 : errno;
  if (core_limit) {
    struct rlimit none = {0, 0};
    core_limit_result = setrlimit(RLIMIT_CORE, &none) == 0 ? 0 : errno;
  }
}

static void take_key(const char *name, int scrub) {
  char **environment = *_NSGetEnviron();
  char **kept = environment;
  for (char **entry = environment; *entry; entry++) {
    if (!entry_has_name(*entry, name)) {
      *kept++ = *entry;
      continue;
    }
    char *value = *entry + strlen(name) + 1;
    size_t size = strlen(value);
    if (size < sizeof key_value) {
      memcpy(key_value, value, size + 1);
      key_size = size;
    }
    if (scrub) memset_s(value, size, 0, size);
  }
  *kept = NULL;
}

static void sanitize(void) {
  char **environment = *_NSGetEnviron();
  char **kept = environment;
  for (char **entry = environment; *entry; entry++)
    for (const char *const *name = allowed_names; *name; name++)
      if (entry_has_name(*entry, *name)) {
        *kept++ = *entry;
        break;
      }
  *kept = NULL;
}

static void read_key_from_launcher(void) {
  ssize_t count;
  while (key_size < sizeof key_value - 1 &&
         ((count = read(KEY_DESCRIPTOR, key_value + key_size, sizeof key_value - 1 - key_size)) > 0 ||
          (count < 0 && errno == EINTR)))
    if (count > 0) key_size += (size_t)count;
  close(KEY_DESCRIPTOR);
}

static _Noreturn void wait_for_daemon(pid_t daemon, int ready) {
  memset_s(key_value, sizeof key_value, 0, sizeof key_value);
  signal(SIGTSTP, SIG_IGN);
  unsigned char byte;
  ssize_t count;
  do {
    count = read(ready, &byte, 1);
  } while (count < 0 && errno == EINTR);
  if (count == 1) _exit(0);
  int status;
  pid_t ended;
  do {
    ended = waitpid(daemon, &status, 0);
  } while (ended < 0 && errno == EINTR);
  if (ended == daemon && WIFEXITED(status)) _exit(WEXITSTATUS(status));
  if (ended == daemon && WIFSIGNALED(status)) _exit(128 + WTERMSIG(status));
  _exit(70);
}

static void launch_by_fork(int deny) {
  int ready[2];
  if (pipe(ready) != 0) _exit(71);
  fcntl(ready[0], F_SETFD, FD_CLOEXEC);
  fcntl(ready[1], F_SETFD, FD_CLOEXEC);
  pid_t daemon = fork();
  if (daemon < 0) _exit(72);
  if (daemon == 0) {
    close(ready[0]);
    launcher_descriptor = ready[1];
    stage = 1;
    // The flag of the parent is not inherited, which --deny-parent-only shows.
    if (deny) deny_result = ptrace(PT_DENY_ATTACH, 0, 0, 0) == 0 ? 0 : errno;
    return;
  }
  close(ready[1]);
  wait_for_daemon(daemon, ready[0]);
}

static void launch_by_spawn(const char **argv) {
  char path[PROC_PIDPATHINFO_MAXSIZE];
  int key[2], ready[2];
  if (proc_pidpath(getpid(), path, sizeof path) <= 0 || pipe(key) != 0 || pipe(ready) != 0) _exit(71);

  static char stage_entry[] = STAGE_VARIABLE "=daemon";
  char **environment = *_NSGetEnviron();
  int count = 0;
  while (environment[count]) count++;
  char **passed = calloc((size_t)count + 2, sizeof *passed);
  if (passed == NULL) _exit(71);
  memcpy(passed, environment, (size_t)count * sizeof *passed);
  passed[count] = stage_entry;

  posix_spawn_file_actions_t actions;
  posix_spawnattr_t attributes;
  posix_spawn_file_actions_init(&actions);
  posix_spawnattr_init(&attributes);
  for (int standard = 0; standard <= 2; standard++) posix_spawn_file_actions_addinherit_np(&actions, standard);
  posix_spawn_file_actions_adddup2(&actions, key[0], KEY_DESCRIPTOR);
  posix_spawn_file_actions_adddup2(&actions, ready[1], READY_DESCRIPTOR);
  // Every descriptor that no action names is closed in the new process.
  posix_spawnattr_setflags(&attributes, POSIX_SPAWN_CLOEXEC_DEFAULT);

  pid_t daemon;
  int error = posix_spawn(&daemon, path, &actions, &attributes, (char *const *)argv, passed);
  if (error != 0) {
    fprintf(stderr, "posix_spawn: %s\n", strerror(error));
    _exit(72);
  }
  close(key[0]);
  close(ready[1]);
  signal(SIGPIPE, SIG_IGN);
  for (size_t sent = 0; sent < key_size;) {
    ssize_t written = write(key[1], key_value + sent, key_size - sent);
    if (written < 0 && errno != EINTR) break;
    if (written > 0) sent += (size_t)written;
  }
  close(key[1]);
  wait_for_daemon(daemon, ready[0]);
}

__attribute__((constructor(101))) static void early(int argc, const char **argv, const char **envp, const char **apple) {
  (void)envp;
  (void)apple;
  microseconds_since_start = age_of_process();
  threaded_at_start = pthread_is_threaded_np();
  for (char **entry = *_NSGetEnviron(); *entry; entry++) variables_at_start++;

  int deny = !has_option(argc, argv, "--no-deny");
  protect(deny, !has_option(argc, argv, "--no-rlimit"));

  const char *mode = option_value(argc, argv, "--launch=");
  const char *name = option_value(argc, argv, "--key-env=");
  if (mode != NULL && strcmp(mode, "spawn") == 0 && getenv(STAGE_VARIABLE) != NULL) {
    stage = 2;
    launcher_descriptor = READY_DESCRIPTOR;
    fcntl(READY_DESCRIPTOR, F_SETFD, FD_CLOEXEC);
    read_key_from_launcher();
    sanitize();
    return;
  }

  if (name != NULL) take_key(name, !has_option(argc, argv, "--no-scrub"));
  if (!has_option(argc, argv, "--no-sanitize")) sanitize();
  if (mode == NULL) return;
  if (strcmp(mode, "fork") == 0) launch_by_fork(deny && !has_option(argc, argv, "--deny-parent-only"));
  if (strcmp(mode, "spawn") == 0) launch_by_spawn(argv);
}

const char *early_key(void) { return key_size == 0 ? NULL : key_value; }
int early_stage(void) { return stage; }
int early_deny_result(void) { return deny_result; }
int early_core_limit_result(void) { return core_limit_result; }
int early_threaded(void) { return threaded_at_start; }
int early_variable_count(void) { return variables_at_start; }
int64_t early_age_microseconds(void) { return microseconds_since_start; }

void early_ready(void) {
  if (launcher_descriptor < 0) return;
  unsigned char byte = 1;
  ssize_t ignored = write(launcher_descriptor, &byte, 1);
  (void)ignored;
  close(launcher_descriptor);
  launcher_descriptor = -1;
}

// A copy on the malloc heap, where TLS and HTTP code would leave one.
void early_keep_heap_copy(const void *bytes, size_t size) {
  static void *copy;
  copy = malloc(size + 1);
  if (copy == NULL) return;
  memcpy(copy, bytes, size);
  ((char *)copy)[size] = 0;
}
