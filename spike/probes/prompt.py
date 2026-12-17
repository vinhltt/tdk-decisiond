#!/usr/bin/env python3
"""Types into the two prompts of the experiment program through a terminal of its own and reports what each one read.

usage: prompt.py <program> <work folder> [extra option of the program ...]
"""
import fcntl
import hashlib
import os
import pty
import select
import signal
import sys
import termios
import time

PROMPT = b"Secret: "
LIMIT_SECONDS = 8


def run(program, options, mode, typed, out):
    if os.path.exists(out):
        os.remove(out)
    master, slave = pty.openpty()
    child = os.fork()
    if child == 0:
        os.setsid()
        fcntl.ioctl(slave, termios.TIOCSCTTY, 0)
        for descriptor in (0, 1, 2):
            os.dup2(slave, descriptor)
        os.closerange(3, 256)
        os.execv(program, [program, "prompt", "--mode=" + mode, "--out=" + out, *options])
    os.set_blocking(master, False)
    screen, pending, started, status = b"", typed, False, None
    deadline = time.monotonic() + LIMIT_SECONDS
    while time.monotonic() < deadline:
        readable, writable, _ = select.select([master], [master] if started and pending else [], [], 0.05)
        if readable:
            try:
                screen += os.read(master, 65536)
            except OSError:
                pass
        if PROMPT in screen:
            started = True
        if writable:
            try:
                pending = pending[os.write(master, pending[:512]):]
            except BlockingIOError:
                pass
        if status is None:
            ended, value = os.waitpid(child, os.WNOHANG)
            if ended:
                status = value
                deadline = min(deadline, time.monotonic() + 0.3)
    hung = status is None
    if hung:
        os.kill(child, signal.SIGKILL)
        os.waitpid(child, 0)
        # With --launch, the program that reads the terminal is a child of the one killed here.
        os.system("pkill -9 -f 'prompt --mode=" + mode + "' >/dev/null 2>&1")
    # A process that is still going to restore the terminal gets a moment to do it.
    time.sleep(0.1)
    echo = bool(termios.tcgetattr(slave)[3] & termios.ECHO)
    canonical = bool(termios.tcgetattr(slave)[3] & termios.ICANON)
    os.close(master)
    os.close(slave)
    outcome = open(out).read() if os.path.exists(out) else "nothing"
    if hung:
        outcome = "HANG"
    elif outcome == "nothing":
        outcome = "ended by signal %d" % os.WTERMSIG(status) if os.WIFSIGNALED(status) else "exit %d" % os.WEXITSTATUS(status)
    return outcome, echo and canonical, screen


def line(content):
    return "line length=%d sha256=%s" % (len(content), hashlib.sha256(content).hexdigest()[:16])


def main():
    program, folder, options = sys.argv[1], sys.argv[2], sys.argv[3:]
    out = os.path.join(folder, "prompt-result")
    cases = []
    for length in (1, 1000, 1023, 1024, 1025, 2000, 4000):
        content = b"k" * length
        cases.append(("length-%d" % length, content + b"\n", line(content)))
    for length in (4001, 5000, 20000):
        cases.append(("length-%d" % length, b"k" * length + b"\n", "too-long"))
    cases += [
        ("backspace", b"abX\x7fc\n", line(b"abc")),
        ("backspace-two-byte-character", "a\u00e9\x7fb\n".encode(), line(b"ab")),
        ("backspace-on-empty", b"\x7f\x7fab\n", line(b"ab")),
        ("erase-line", b"wrong\x15right\n", line(b"right")),
        ("carriage-return", b"abc\r", line(b"abc")),
        ("ctrl-d-on-empty", b"\x04", "cancelled"),
        ("ctrl-c", b"abc\x03", "ended by signal 2"),
        ("ctrl-backslash", b"abc\x1c", "ended by signal 3"),
        ("ctrl-z-ignored", b"ab\x1ac\n", line(b"abc")),
    ]
    for mode in ("canonical", "own-editor"):
        for name, typed, expected in cases:
            outcome, restored, screen = run(program, options, mode, typed, out)
            shown = screen.split(PROMPT, 1)[-1]
            leaked = b"kk" in shown or b"ab" in shown or b"wrong" in shown
            verdict = "as-expected" if outcome == expected else "DIFFERENT"
            print("RESULT|prompt|%s %s %s|%s|%s; terminal_restored=%s typed_text_shown=%s" % (
                mode, name, " ".join(options) or "no-launcher", verdict, outcome, restored, leaked), flush=True)


main()
