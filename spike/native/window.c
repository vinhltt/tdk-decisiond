// Starts a program with a secret in its environment and reads that environment from outside as fast as it can, to measure
// for how long the secret is visible after exec.
//   window <variable> <file with the secret> <program> <arguments...>
#include <crt_externs.h>
#include <errno.h>
#include <signal.h>
#include <spawn.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/sysctl.h>
#include <sys/wait.h>
#include <time.h>
#include <unistd.h>

int main(int argc, char **argv) {
  if (argc < 4) return 64;
  static char secret[4096], buffer[1024 * 1024];
  FILE *file = fopen(argv[2], "r");
  if (file == NULL) return 66;
  size_t secret_size = fread(secret, 1, sizeof secret - 1, file);
  fclose(file);
  setenv(argv[1], secret, 1);

  pid_t child;
  uint64_t start = clock_gettime_nsec_np(CLOCK_UPTIME_RAW);
  int error = posix_spawn(&child, argv[3], NULL, NULL, argv + 3, *_NSGetEnviron());
  if (error != 0) {
    printf("HARNESS-ERROR posix_spawn: %s\n", strerror(error));
    return 70;
  }
  uint64_t spawned = clock_gettime_nsec_np(CLOCK_UPTIME_RAW);
  uint64_t last_hit = 0;
  int hits = 0, reads = 0, refusals = 0;
  // Long enough for the runtime to start; the program itself stays alive longer than that.
  while (clock_gettime_nsec_np(CLOCK_UPTIME_RAW) - spawned < 700ull * 1000 * 1000) {
    int name[3] = {CTL_KERN, KERN_PROCARGS2, child};
    size_t size = sizeof buffer;
    if (sysctl(name, 3, buffer, &size, NULL, 0) != 0) {
      refusals++;
      continue;
    }
    reads++;
    if (memmem(buffer, size, secret, secret_size) != NULL) {
      hits++;
      last_hit = clock_gettime_nsec_np(CLOCK_UPTIME_RAW);
    }
  }
  int status = 0;
  int ended = waitpid(child, &status, WNOHANG) == child;
  printf("reads=%d hits=%d refused=%d last_hit_after_spawn_call_ms=%.3f spawn_call_ms=%.3f still_running=%d\n", reads, hits, refusals,
         last_hit == 0 ? 0.0 : (double)(last_hit - start) / 1e6, (double)(spawned - start) / 1e6, !ended);
  if (!ended) {
    kill(child, SIGKILL);
    waitpid(child, &status, 0);
  }
  return 0;
}
