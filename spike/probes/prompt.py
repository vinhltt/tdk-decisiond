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


def lead(program, options, mode, out, slave, report):
    """Does what a shell does: owns the terminal, runs the program in the foreground and looks at the terminal afterwards."""
    os.setsid()
    fcntl.ioctl(slave, termios.TIOCSCTTY, 0)
    for descriptor in (0, 1, 2):
        os.dup2(slave, descriptor)
    signal.signal(signal.SIGTTOU, signal.SIG_IGN)
    child = os.fork()
    if child == 0:
        os.setpgid(0, 0)
        os.tcsetpgrp(0, os.getpid())
        signal.signal(signal.SIGTTOU, signal.SIG_DFL)
        os.closerange(3, 256)
        os.execv(program, [program, "prompt", "--mode=" + mode, "--out=" + out, *options])
    os.write(report, b"%d\n" % child)
    _, status = os.waitpid(child, 0)
    # A process that is still going to restore the terminal gets a moment to do it.
    time.sleep(0.1)
    os.tcsetpgrp(0, os.getpgrp())
    flags = termios.tcgetattr(0)[3]
    os.write(report, b"%d %d\n" % (status, bool(flags & termios.ECHO) and bool(flags & termios.ICANON)))


def run(program, options, mode, typed, out):
    if os.path.exists(out):
        os.remove(out)
    master, slave = pty.openpty()
    report, report_end = os.pipe()
    leader = os.fork()
    if leader == 0:
        try:
            os.close(master)
            lead(program, options, mode, out, slave, report_end)
        finally:
            os._exit(0)
    os.close(slave)
    os.close(report_end)
    os.set_blocking(master, False)
    screen, told, pending, started, hung = b"", b"", typed, False, False
    deadline = time.monotonic() + LIMIT_SECONDS
    while told.count(b"\n") < 2:
        if time.monotonic() > deadline and not hung:
            hung = True
            os.kill(int(told.split()[0]), signal.SIGKILL)
            # With --launch, the program that reads the terminal is a child of the one killed here.
            os.system("pkill -9 -f 'prompt --mode=" + mode + "' >/dev/null 2>&1")
        readable, writable, _ = select.select([master, report], [master] if started and pending else [], [], 0.05)
        if master in readable:
            try:
                screen += os.read(master, 65536)
            except OSError:
                pass
        if report in readable:
            part = os.read(report, 4096)
            if not part:
                break
            told += part
        if PROMPT in screen:
            started = True
        if writable:
            try:
                pending = pending[os.write(master, pending[:512]):]
            except BlockingIOError:
                pass
    os.waitpid(leader, 0)
    os.close(master)
    os.close(report)
    status, restored = (int(value) for value in told.split()[1:3])
    if hung:
        outcome = "HANG"
    elif os.path.exists(out):
        outcome = open(out).read()
    else:
        outcome = "ended by signal %d" % os.WTERMSIG(status) if os.WIFSIGNALED(status) else "exit %d" % os.WEXITSTATUS(status)
    return outcome, bool(restored), screen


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
