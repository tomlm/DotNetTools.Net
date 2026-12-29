// The part a browser needs in JavaScript: start .NET and connect it to xterm.js. The rest is in Program.cs.
import { Terminal } from './xterm/xterm.mjs';
import { dotnet } from './_framework/dotnet.js';

const box = document.getElementById('term'), status = document.getElementById('status');
const term = window.term = new Terminal({ convertEol: true });
const state = window.state = { output: '', result: null };
term.open(box);

function fit() {
  const area = box.getBoundingClientRect(), screen = document.querySelector('.xterm-screen').getBoundingClientRect();
  const cols = Math.floor(area.width / (screen.width / term.cols)), rows = Math.floor(area.height / (screen.height / term.rows));
  if (cols > 1 && rows > 0 && (cols !== term.cols || rows !== term.rows)) term.resize(cols, rows);
}
fit();
new ResizeObserver(fit).observe(box);
term.focus();

try {
  // On .NET 11 a thread with no pre-created worker never runs (dotnet/runtime#136492), so this
  // caps how many threads an app can have at once, including .NET's own.
  const runtime = await dotnet.withConfig({ pthreadPoolInitialSize: 20 }).create();
  const decoder = new TextDecoder(), encoder = new TextEncoder();
  runtime.setModuleImports('fauxole', {
    write: data => {
      const bytes = Uint8Array.from(data);
      state.output += decoder.decode(bytes, { stream: true });
      term.write(bytes);
    },
  });
  const { Runner } = await runtime.getAssemblyExports('Host');
  const { TerminalInput } = (await runtime.getAssemblyExports('System.Console')).System.ConsolePal;
  await TerminalInput.OnResize(term.cols, term.rows);
  term.onResize(({ cols, rows }) => TerminalInput.OnResize(cols, rows));
  term.onData(text => TerminalInput.OnInput(encoder.encode(text)));
  // Without this Environment.GetCommandLineArgs is empty, and System.CommandLine for one then crashes.
  await runtime.runMain('Host', JSON.parse(await Runner.CommandLine(location.href)));
  state.result = await Runner.Start(location.href);
} catch (e) {
  state.result = 'host error: ' + (e.stack ?? e);
}
status.textContent = state.result;
