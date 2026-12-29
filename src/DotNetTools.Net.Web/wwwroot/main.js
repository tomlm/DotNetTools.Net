// The part a browser needs in JavaScript: start .NET and connect it to xterm.js. The rest is in Program.cs.
import { Terminal } from './xterm/xterm.mjs';
import { Unicode11Addon } from './xterm/addon-unicode11.mjs';
import { ClipboardAddon } from './xterm/addon-clipboard.mjs';
import { ImageAddon } from './xterm/addon-image.mjs';
import { WebglAddon } from './xterm/addon-webgl.mjs';
import { addTouch } from './touch.js';
import { dotnet } from './_framework/dotnet.js';

const element = id => document.getElementById(id);
const status = text => { element('status').textContent = text; };

const tool = /^\/tools?\/([\w.-]+?)(?:\.nupkg)?(?:\/|$)/.exec(location.pathname)?.[1];
const name = tool ?? new URLSearchParams(location.search).get('app')?.split('/').pop().replace(/\.dll$/, '') ?? 'DotNetTools.NET';
document.title = element('title').textContent = name;
if (tool) {
  element('package').querySelector('a').href = `https://www.nuget.org/packages/${tool}`;
  element('package').hidden = false;
}

// addon-image 0.9.0 asks for a desynchronized canvas, which some GPUs draw as opaque: the first image would
// black out all the text. Fixed upstream in xtermjs/xterm.js#5766; remove this once a release has it.
const getContext = HTMLCanvasElement.prototype.getContext;
HTMLCanvasElement.prototype.getContext = function (type, options) {
  return getContext.call(this, type, options?.desynchronized ? { ...options, desynchronized: false } : options);
};

const box = element('terminal');
const term = window.term = new Terminal({
  allowProposedApi: true, // required by the unicode11 addon
  convertEol: true,
  fontFamily: '"Cascadia Mono", Consolas, "DejaVu Sans Mono", Menlo, monospace',
  fontSize: 15,
  theme: { background: '#000000' },
});
const state = window.state = { output: '', result: null };
term.loadAddon(new Unicode11Addon());
term.unicode.activeVersion = '11';
term.loadAddon(new ClipboardAddon());
term.loadAddon(new ImageAddon({ sixelSupport: true, iipSupport: false }));
term.open(box);
// Kitty's pointer shapes (OSC 22), which xterm.js lacks: "name" shows that CSS cursor, nothing resets it, and "?name,name"
// asks which ones there are.
const isShape = name => /^[a-z-]+$/.test(name) && CSS.supports('cursor', name);
term.parser.registerOscHandler(22, data => {
  if (data.startsWith('?')) term.input(`\x1b]22;${data.slice(1).split(',').map(name => isShape(name) ? 1 : 0)}\x1b\\`, false);
  else if (!data || isShape(data)) term.element.style.cursor = data;
  return true;
});
// Ask browser and extension writing helpers to leave xterm's hidden text box alone; they draw over the app's cursor.
for (const [name, value] of Object.entries({
  writingsuggestions: 'false', autocomplete: 'off', spellcheck: 'false',
  'data-gramm': 'false', 'data-gramm_editor': 'false', 'data-enable-grammarly': 'false', 'data-ms-editor': 'false',
})) term.textarea.setAttribute(name, value);
addTouch(term, box, element('keyboard'));
// WebGL draws box-drawing and block characters itself, so they join up whatever the font.
try {
  const webgl = new WebglAddon();
  webgl.onContextLoss(() => webgl.dispose());
  term.loadAddon(webgl);
} catch (e) {
  console.warn('WebGL renderer unavailable, using the DOM renderer', e);
}

// With display scaling or browser zoom a cell can be, say, 8.67 pixels wide. Apps are told whole pixels, so their images
// would not fill their cells. This takes the font size that needs the least padding to make cells whole.
let scale = 0;
function wholeCells() {
  if (scale === devicePixelRatio) return;
  scale = devicePixelRatio;
  const padding = size => {
    const error = i => Math.abs((size + i) / scale - Math.round((size + i) / scale));
    return [0, 1, 2, 3, 4, 5, 6].reduce((best, i) => error(i) < error(best) - 0.001 ? i : best);
  };
  const measure = fontSize => {
    Object.assign(term.options, { fontSize, letterSpacing: 0, lineHeight: 1 });
    const screen = box.querySelector('.xterm-screen').getBoundingClientRect();
    const width = Math.round(screen.width / term.cols * scale), height = Math.round(screen.height / term.rows * scale);
    return { fontSize, letterSpacing: padding(width), lineHeight: (height + padding(height) + 0.01) / height };
  };
  Object.assign(term.options, [15, 14, 16].map(measure).reduce((best, m) => m.letterSpacing < best.letterSpacing ? m : best));
}

function fit() {
  wholeCells();
  const area = box.getBoundingClientRect(), screen = box.querySelector('.xterm-screen').getBoundingClientRect();
  const cols = Math.floor(area.width / (screen.width / term.cols)), rows = Math.floor(area.height / (screen.height / term.rows));
  if (cols > 1 && rows > 0 && (cols !== term.cols || rows !== term.rows)) term.resize(cols, rows);
}
fit();
new ResizeObserver(fit).observe(box);
term.focus();
term.write('Loading…');

try {
  // On .NET 11 a thread with no pre-created worker never runs (dotnet/runtime#136492), so this
  // caps how many threads an app can have at once, including .NET's own.
  const runtime = await dotnet.withConfig({ pthreadPoolInitialSize: 20 }).create();
  const decoder = new TextDecoder(), encoder = new TextEncoder();
  runtime.setModuleImports('page', {
    write: data => {
      const bytes = Uint8Array.from(data);
      state.output += decoder.decode(bytes, { stream: true });
      term.write(bytes);
    },
  });
  const { Runner } = await runtime.getAssemblyExports('DotNetTools.Net.Web');
  // ?os=browser leaves .NET's own answer, for testing what apps do on a system they don't know.
  if (new URLSearchParams(location.search).get('os') !== 'browser') await Runner.SayWindows();
  const { TerminalInput } = (await runtime.getAssemblyExports('System.Console')).System.ConsolePal;
  await TerminalInput.OnResize(term.cols, term.rows);
  term.onResize(({ cols, rows }) => TerminalInput.OnResize(cols, rows));
  term.onData(text => TerminalInput.OnInput(encoder.encode(text)));
  // Without this Environment.GetCommandLineArgs is empty, and System.CommandLine for one then crashes.
  await runtime.runMain('DotNetTools.Net.Web', JSON.parse(await Runner.CommandLine(location.href)));
  term.write('\r\x1b[K');
  status('Running');
  state.result = await Runner.Start(location.href);
} catch (e) {
  state.result = 'host error: ' + (e.stack ?? e);
}

const exit = /^exit (-?\d+)/.exec(state.result);
status(exit ? `Exited with code ${exit[1]}` : 'Stopped by an error');
if (!exit) term.write(`\r\n\x1b[91m${state.result}\x1b[0m\r\n`);
