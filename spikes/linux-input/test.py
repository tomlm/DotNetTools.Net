"""Plays the terminal for the test app: sends the same input to both consoles and compares the events.
Run on Linux: python3 test.py [app folder]"""
import concurrent.futures, fcntl, os, pty, re, select, signal, struct, sys, tempfile, termios, time

APP = os.path.join(sys.argv[1] if len(sys.argv) > 1 else os.path.join(os.path.dirname(os.path.abspath(__file__)), 'out/app'), 'ConsoloniaText.dll')
E = '\x1b'
COMMON = [('a', 'a'), ('A', 'A'), ('1', '1'), ('é', 'é'), ('emoji', '😀'), ('Enter', '\r'), ('Tab', '\t'), ('Backspace', '\x7f'),
          ('Esc', E), ('Ctrl+A', '\x01'), ('Ctrl+C', '\x03'), ('Ctrl+Z', '\x1a'), ('Alt+x', E + 'x'), ('Up', E + 'OA'), ('Ctrl+Right', E + '[1;5C'),
          ('Shift+Left', E + '[1;2D'), ('Home', E + 'OH'), ('End', E + 'OF'), ('Delete', E + '[3~'), ('PageUp', E + '[5~'), ('Shift+Tab', E + '[Z'),
          ('F1', E + 'OP'), ('F5', E + '[15~'), ('F12', E + '[24~'), ('Shift+F5', E + '[15;2~'),
          ('paste', E + '[200~one\rtwo é😀' + E + '[201~'), ('fast text', 'hello world, quickly')]
MOUSE = [('press', '[<0;%d;%dM'), ('drag', '[<32;%d;%dM'), ('release', '[<0;%d;%dm'), ('move', '[<35;%d;%dM'), ('wheel', '[<65;%d;%dM')]
KITTY = [('k a', E + '[97u'), ('k a up', E + '[97;1:3u'), ('k !', E + '[49:33;2u'), ('k Alt', E + '[57443u'), ('k Ctrl+Enter', E + '[13;5u'), ('k Up', E + '[A'), ('k Up up', E + '[1;1:3A')]


class Terminal:
    def __init__(self, console, kitty, *flags):
        self.kitty, self.seen = kitty, ''
        self.log = tempfile.mktemp()
        self.master, self.slave = pty.openpty()
        self.resize(100, 30)
        self.before = termios.tcgetattr(self.slave)
        self.pid = os.fork()
        if self.pid == 0:
            os.setsid()
            fcntl.ioctl(self.slave, termios.TIOCSCTTY, 0)
            for fd in range(3): os.dup2(self.slave, fd)
            env = {k: v for k, v in os.environ.items() if k in ('PATH', 'HOME')}
            env.update(TERM='xterm-256color', LANG='C.UTF-8')
            os.execvpe('dotnet', ['dotnet', APP, console, self.log, *flags], env)

    def resize(self, cols, rows):
        fcntl.ioctl(self.master, termios.TIOCSWINSZ, struct.pack('HHHH', rows, cols, cols * 10, rows * 20))

    def pump(self, seconds):
        end = time.time() + seconds
        while (left := end - time.time()) > 0:
            if not select.select([self.master], [], [], left)[0]: return
            try: out = os.read(self.master, 65536).decode('utf-8', 'replace')
            except OSError: return
            self.seen += out
            for q in re.findall(r'\x1b\[(?:6n|c|0c|14t|\?u|\?\d+\$p)', out):
                r = {'6n': '[1;1R', 'c': '[?62;22c', '0c': '[?62;22c', '14t': '[4;600;1000t' if self.kitty else '', '?u': '[?0u' if self.kitty else ''}.get(q[2:])
                if r is None: r = '[?1016;2$y' if self.kitty and '1016' in q else ''
                if r: os.write(self.master, (E + r).encode())

    def lines(self):
        try: return open(self.log, encoding='utf-8').read().splitlines()
        except FileNotFoundError: return []

    def start(self):
        end = time.time() + 20
        while 'Exit' not in re.sub(r'\x1b\[[^a-zA-Z]*[a-zA-Z]', '', self.seen) and time.time() < end: self.pump(.1)
        self.pump(.7)
        return self.lines()[0] if self.lines() else 'NO START ' + self.seen[-600:]

    def send(self, data, wait=.25):
        n = len(self.lines())
        for part in data if isinstance(data, list) else [data]:
            os.write(self.master, part.encode())
            self.pump(.015 if isinstance(data, list) else wait)
        self.pump(wait)
        return self.lines()[n:]

    def finish(self):
        """Exit through the Exit button's access key, and report whether the terminal was left as it was."""
        self.send(E + 'e', 1.5)
        pid, status = os.waitpid(self.pid, os.WNOHANG)
        if pid == 0:
            os.kill(self.pid, signal.SIGKILL); os.waitpid(self.pid, 0)
            return 'did not exit'
        after = termios.tcgetattr(self.slave)
        on = {m for m in re.findall(r'\x1b\[\?(\d+)h', self.seen)}
        left_on = [m for m in on if self.seen.rfind(f'{E}[?{m}l') < self.seen.rfind(f'{E}[?{m}h')]
        return f'exit {os.waitstatus_to_exitcode(status)}, terminal settings {"restored" if after == self.before else "CHANGED"}, modes left on: {left_on or "none"}'


def compare(console, kitty):
    t = Terminal(console, kitty)
    out = {'start': [t.start()]}
    for name, data in COMMON: out[name] = t.send(data)
    for name, data in MOUSE: out['mouse ' + name] = t.send(E + data % ((405, 245) if kitty else (41, 13)))
    if kitty:
        for name, data in KITTY: out[name] = t.send(data)
    t.resize(120, 40); out['resize'] = t.send('', .5)
    out['finish'] = [t.finish()]
    return out


def extra(_):
    t = Terminal('ansi', False)
    t.start()
    r = {'split mouse': t.send([E + '[<0;4', '1;13M' + E + '[<0;41', ';13m']), 'split arrow': t.send([E, 'O', 'A'])}
    n = len(t.lines())
    os.write(t.master, b'\xc3'); t.pump(.05); os.write(t.master, b'\xa9'); t.pump(.3)
    r['split é'] = t.lines()[n:]
    r['focus'] = t.send(E + '[I' + E + '[O')
    n = len(t.lines())
    os.write(t.master, ''.join(f'{E}[<35;{1 + i % 99};{1 + i % 29}M' for i in range(2000)).encode()); t.pump(2)
    r['2000 moves'] = [str(sum(l.startswith('mouse Move') for l in t.lines()[n:]))]
    r['finish'] = [t.finish()]
    return r


def children(console):
    t = Terminal(console, False, 'child', 'idle')
    t.start(); t.pump(13)
    r = {'idle': [l for l in t.lines() if l.startswith(('cpu', 'child'))], 'typing after a child ran': t.send('b')}
    r['finish'] = [t.finish()]
    return r


with concurrent.futures.ProcessPoolExecutor() as pool:
    jobs = {(c, k): pool.submit(compare, c, k) for c in ('curses', 'ansi') for k in (False, True)}
    more = pool.submit(extra, 0), pool.submit(children, 'ansi'), pool.submit(children, 'curses')
    for kitty in (False, True):
        old, new = jobs['curses', kitty].result(), jobs['ansi', kitty].result()
        same = [n for n in new if n not in ('start', 'finish') and old[n] == new[n]]
        print(f'\n=== {"kitty" if kitty else "xterm"}: {len(same)} of {len(new) - 2} identical')
        for n in new:
            if n not in same: print(f'{n}\n   curses {" | ".join(old[n])}\n   ansi   {" | ".join(new[n])}')
    for m in more:
        print()
        for n, v in m.result().items(): print(f'{n}: {" | ".join(v or [])}')
