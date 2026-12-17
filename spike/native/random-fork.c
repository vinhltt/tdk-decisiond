// Shows whether a forked child repeats the random numbers of its parent.
#include <CommonCrypto/CommonRandom.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/wait.h>
#include <unistd.h>

int main(void) {
  unsigned char warm[32], mine[2][16], other[2][16];
  // Both generators have state before the fork.
  arc4random_buf(warm, sizeof warm);
  CCRandomGenerateBytes(warm, sizeof warm);
  int ends[2];
  if (pipe(ends) != 0) return 70;
  pid_t child = fork();
  arc4random_buf(mine[0], sizeof mine[0]);
  if (CCRandomGenerateBytes(mine[1], sizeof mine[1]) != kCCSuccess) return 71;
  if (child == 0) {
    if (write(ends[1], mine, sizeof mine) != (ssize_t)sizeof mine) return 72;
    return 0;
  }
  if (read(ends[0], other, sizeof other) != (ssize_t)sizeof other) return 73;
  waitpid(child, NULL, 0);
  printf("arc4random_repeats=%d CCRandomGenerateBytes_repeats=%d\n", memcmp(mine[0], other[0], 16) == 0,
         memcmp(mine[1], other[1], 16) == 0);
  return 0;
}
