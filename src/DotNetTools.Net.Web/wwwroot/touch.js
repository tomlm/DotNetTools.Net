// Touch for xterm.js, which treats a tap as a mouse click and opens the on-screen keyboard each time. Here:
// - a tap clicks, and opens the keyboard only over something that takes text,
// - a swipe turns the mouse wheel, or scrolls the history of an app that doesn't use the mouse, and
// - a long press right-clicks, or drags with the left button if the finger then moves.
// Apps need no changes. They see ordinary mouse input, made from the events below, which xterm.js encodes.

const slop = 10; // how many pixels a finger may wander and still be tapping
const longPress = 500, settle = 300; // ms; settle is how long an app gets to react to a tap
const wheelLines = 3; // the lines an app is taken to scroll for one wheel step

export function addTouch(term, box, button) {
  const text = term.textarea, screen = term.element.querySelector('.xterm-screen');

  // The app's text cursor (DECTCEM). Some apps hide it while they draw, so it counts as hidden only after a moment.
  let shown = true, hiddenAt = 0;
  const watchCursor = (final, show) => term.parser.registerCsiHandler({ prefix: '?', final }, params => {
    if (params.includes(25)) {
      if (shown && !show) hiddenAt = performance.now();
      shown = show;
    }
    return false; // xterm.js handles it too
  });
  watchCursor('h', true);
  watchCursor('l', false);
  const cursorShown = () => shown || performance.now() - hiddenAt < 100;
  const cursorAt = ({ y }) => {
    const { top, height } = screen.getBoundingClientRect();
    return cursorShown() && Math.floor((y - top) / height * term.rows) === term.buffer.active.cursorY;
  };
  // The pointer shape the app last asked for (OSC 22, see main.js). Only 'text' is telling: many apps leave their text
  // fields at 'default', or don't use shapes at all.
  const overText = () => term.element.style.cursor === 'text';

  // xterm.js keeps the focus in its text box, for typing. inputmode="none" allows that without the on-screen keyboard.
  // Browsers look at it when the box gets the focus, so changing it means focusing again, which the app shouldn't notice.
  let refocusing = false;
  for (const type of ['focus', 'blur']) window.addEventListener(type, e => { if (refocusing && e.target === text) e.stopImmediatePropagation(); }, true);
  const wanted = () => text.inputMode !== 'none';
  // The visitor can close the keyboard without the page being told, but then the visible part of the page grows back.
  const covered = () => !window.visualViewport || innerHeight - visualViewport.height * visualViewport.scale > 100;
  function keyboard(open) {
    button.setAttribute('aria-pressed', open);
    if (open === wanted() && document.activeElement === text && (!open || covered())) return;
    text.inputMode = open ? 'text' : 'none';
    refocusing = document.activeElement === text;
    if (refocusing) text.blur();
    text.focus({ preventScroll: true });
    refocusing = false;
  }

  // Without a touch screen nothing changes. A computer that has one starts here at the first touch.
  let on = false;
  function start() {
    if (on) return;
    on = true;
    button.hidden = false;
    text.inputMode = 'none';
    text.setAttribute('autocapitalize', 'off');
    text.setAttribute('autocorrect', 'off');
  }
  if (matchMedia('(pointer: coarse)').matches) start();
  window.visualViewport?.addEventListener('resize', () => button.setAttribute('aria-pressed', wanted() && covered()));
  button.addEventListener('mousedown', e => e.preventDefault()); // keeps the focus in the terminal
  button.addEventListener('click', () => keyboard(!(wanted() && covered())));

  const mouse = (type, at, button = 0, buttons = 0) => screen.dispatchEvent(new MouseEvent(type, {
    clientX: at.x, clientY: at.y, button, buttons, detail: 1, bubbles: true, cancelable: true, view: window,
  }));
  const usesMouse = () => term.modes.mouseTrackingMode !== 'none';
  function click(at, button) {
    mouse('mousedown', at, button, button === 2 ? 2 : 1);
    mouse('mouseup', at, button);
  }

  // Scrolls what is at a place by a distance in pixels. What is left of a line waits for the next call.
  let left = 0;
  function scroll(at, distance) {
    const history = !usesMouse() && term.buffer.active.type === 'normal';
    const step = screen.getBoundingClientRect().height / term.rows * (usesMouse() ? wheelLines : 1);
    left += distance;
    const steps = Math.trunc(left / step);
    left -= steps * step;
    if (history) term.scrollLines(steps);
    // One event for each step. For a full-screen app that doesn't use the mouse, xterm.js makes them arrow keys.
    else for (let i = 0; i < Math.abs(steps); i++) {
      screen.dispatchEvent(new WheelEvent('wheel', {
        clientX: at.x, clientY: at.y, deltaY: Math.sign(steps), deltaMode: WheelEvent.DOM_DELTA_LINE, bubbles: true, cancelable: true, view: window,
      }));
    }
  }

  // After a swipe the scrolling carries on and slows down, until the next touch.
  let coasting = 0;
  function coast(at, speed) {
    let last = performance.now();
    const frame = now => {
      const ms = Math.max(0, now - last);
      last = now;
      scroll(at, speed * ms);
      speed *= Math.exp(-ms / 325);
      if (Math.abs(speed) > 0.05) coasting = requestAnimationFrame(frame);
    };
    coasting = requestAnimationFrame(frame);
  }

  let touch = null; // { from, at, kind: 'tap' | 'swipe' | 'held' | 'drag', ... }
  let settling = 0;
  function finish() {
    clearTimeout(touch?.timer);
    touch = null;
  }

  box.addEventListener('touchstart', e => {
    e.stopPropagation(); // xterm.js has touch handling of its own, on the document
    start();
    cancelAnimationFrame(coasting);
    if (touch || e.touches.length > 1) { // a second finger: the browser's pinch zoom
      if (touch?.kind === 'drag') mouse('mouseup', touch.at);
      finish();
      return;
    }
    clearTimeout(settling);
    const { clientX: x, clientY: y } = e.touches[0], at = { x, y };
    const mine = touch = { from: at, at, kind: 'tap', speed: 0, time: e.timeStamp };
    mine.timer = setTimeout(() => { mine.kind = 'held'; navigator.vibrate?.(10); }, longPress);
    left = 0;
    // Hovering first gives the app time to say, through the pointer's shape, what is under the finger before it lifts.
    // iPhones open the keyboard only while the finger lifts.
    if (term.modes.mouseTrackingMode === 'any') mouse('mousemove', at);
  }, { passive: true });

  box.addEventListener('touchmove', e => {
    e.stopPropagation();
    if (!touch) return;
    if (e.cancelable) e.preventDefault();
    const { clientX: x, clientY: y } = e.touches[0], at = { x, y };
    if (touch.kind === 'tap' || touch.kind === 'held') {
      if (Math.hypot(x - touch.from.x, y - touch.from.y) < slop) return;
      clearTimeout(touch.timer);
      if (touch.kind === 'held') mouse('mousedown', touch.from, 0, 1);
      touch.kind = touch.kind === 'held' ? 'drag' : 'swipe';
    }
    if (touch.kind === 'drag') mouse('mousemove', at, 0, 1);
    else {
      const distance = touch.at.y - y, ms = Math.max(1, e.timeStamp - touch.time);
      touch.speed = 0.7 * distance / ms + 0.3 * touch.speed;
      touch.time = e.timeStamp;
      scroll(touch.from, distance);
    }
    touch.at = at;
  }, { passive: false });

  box.addEventListener('touchend', e => {
    e.stopPropagation();
    if (!touch) return;
    if (e.cancelable) e.preventDefault(); // or the browser clicks as well
    const { kind, from, at, speed, time } = touch;
    finish();
    if (kind === 'drag') mouse('mouseup', at);
    else if (kind === 'held') { if (usesMouse()) click(from, 2); }
    else if (kind === 'swipe') { if (e.timeStamp - time < 50) coast(from, speed); }
    else if (!usesMouse()) keyboard(true); // a tap can only mean typing
    else {
      // The sure cases first, because iPhones may not open the keyboard later on.
      if (overText() || cursorAt(from)) keyboard(true);
      click(from, 0);
      // A text cursor after the tap means that there is something to type in.
      settling = setTimeout(() => keyboard(overText() || cursorShown()), settle);
    }
  }, { passive: false });

  box.addEventListener('touchcancel', e => {
    e.stopPropagation();
    if (touch?.kind === 'drag') mouse('mouseup', touch.at);
    finish();
  });

  // Android's long press also asks for a context menu, for which xterm.js moves its text box.
  box.addEventListener('contextmenu', e => {
    if (!touch) return;
    e.preventDefault();
    e.stopPropagation();
  }, true);
}
