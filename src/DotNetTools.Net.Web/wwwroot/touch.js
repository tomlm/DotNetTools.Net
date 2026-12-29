// Touch for xterm.js, which treats a tap as a mouse click and opens the on-screen keyboard each time. Here:
// - a tap clicks,
// - a swipe turns the mouse wheel, with Shift to go sideways, or scrolls the history of an app that doesn't use the mouse, and
// - a long press right-clicks, or drags with the left button if the finger then moves.
// Only the button in the title bar opens the keyboard.
// Apps need no changes. They see ordinary mouse input, made from the events below, which xterm.js encodes.

const slop = 10; // how many pixels a finger may wander and still be tapping
const longPress = 500; // ms
const wheelLines = 3, wheelColumns = 3; // how far an app is taken to scroll for one wheel step

export function addTouch(term, box, button) {
  const text = term.textarea, screen = term.element.querySelector('.xterm-screen');

  // xterm.js keeps the focus in its text box, for typing. inputmode="none" allows that without the on-screen keyboard.
  // Browsers look at it when the box gets the focus, so changing it means focusing again, which the app shouldn't notice.
  let refocusing = false;
  for (const type of ['focus', 'blur']) window.addEventListener(type, e => { if (refocusing && e.target === text) e.stopImmediatePropagation(); }, true);
  // The page isn't told about the keyboard, but it covers part of the page.
  const covered = () => !window.visualViewport || innerHeight - visualViewport.height * visualViewport.scale > 100;
  // Chrome and Edge can be asked for it. On Windows, giving the text box the focus isn't enough.
  const direct = navigator.virtualKeyboard;
  function keyboard(open) {
    button.setAttribute('aria-pressed', open);
    text.inputMode = open ? 'text' : 'none';
    refocusing = document.activeElement === text;
    if (refocusing) text.blur();
    text.focus({ preventScroll: true });
    refocusing = false;
    if (open) direct?.show(); else direct?.hide();
  }

  // Without a touch screen nothing changes. A computer that has one starts here at the first touch.
  let on = false;
  function start() {
    if (on) return;
    on = true;
    button.hidden = false;
    text.inputMode = 'none';
    text.setAttribute('virtualkeyboardpolicy', 'manual'); // show() needs this
    text.setAttribute('autocapitalize', 'off');
    text.setAttribute('autocorrect', 'off');
  }
  if (matchMedia('(pointer: coarse)').matches) start();
  // The visitor can also close it with the phone's own controls. The next tap must not bring it back.
  function closed() {
    if (!on) return;
    text.inputMode = 'none';
    button.setAttribute('aria-pressed', false);
  }
  let wasCovered = false;
  window.visualViewport?.addEventListener('resize', () => {
    if (wasCovered && !covered()) closed();
    wasCovered = covered();
  });
  text.addEventListener('blur', closed); // iPhones take the focus away
  button.addEventListener('mousedown', e => e.preventDefault()); // keeps the focus in the terminal
  button.addEventListener('click', () => keyboard(text.inputMode === 'none'));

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
  function scroll(at, distance, sideways) {
    if (sideways) {
      if (!usesMouse()) return;
      left += distance;
      const step = screen.getBoundingClientRect().width / term.cols * wheelColumns, steps = Math.trunc(left / step);
      left -= steps * step;
      // xterm.js ignores the wheel when Shift is down, so this goes to the part of it that writes mouse reports.
      const { _mouseService, coreMouseService } = term._core;
      const place = _mouseService.getMouseReportCoords({ clientX: at.x, clientY: at.y }, screen);
      if (place) for (let i = 0; i < Math.abs(steps); i++) {
        coreMouseService.triggerMouseEvent({ ...place, button: 4, action: steps > 0 ? 1 : 0, ctrl: false, alt: false, shift: true });
      }
      return;
    }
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
  function coast(at, speed, sideways) {
    let last = performance.now();
    const frame = now => {
      const ms = Math.max(0, now - last);
      last = now;
      scroll(at, speed * ms, sideways);
      speed *= Math.exp(-ms / 325);
      if (Math.abs(speed) > 0.05) coasting = requestAnimationFrame(frame);
    };
    coasting = requestAnimationFrame(frame);
  }

  let touch = null; // { from, at, kind: 'tap' | 'swipe' | 'held' | 'drag', ... }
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
    const { clientX: x, clientY: y } = e.touches[0], at = { x, y };
    const mine = touch = { from: at, at, kind: 'tap', speed: 0, time: e.timeStamp };
    mine.timer = setTimeout(() => { mine.kind = 'held'; navigator.vibrate?.(10); }, longPress);
    left = 0;
    // A mouse is always moved to a place before it clicks there.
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
      touch.sideways = Math.abs(x - touch.from.x) > Math.abs(y - touch.from.y);
      touch.kind = touch.kind === 'held' ? 'drag' : 'swipe';
    }
    if (touch.kind === 'drag') mouse('mousemove', at, 0, 1);
    else {
      const distance = touch.sideways ? touch.at.x - x : touch.at.y - y, ms = Math.max(1, e.timeStamp - touch.time);
      touch.speed = 0.7 * distance / ms + 0.3 * touch.speed;
      touch.time = e.timeStamp;
      scroll(touch.from, distance, touch.sideways);
    }
    touch.at = at;
  }, { passive: false });

  box.addEventListener('touchend', e => {
    e.stopPropagation();
    if (!touch) return;
    if (e.cancelable) e.preventDefault(); // or the browser clicks as well
    const { kind, from, at, speed, time, sideways } = touch;
    finish();
    if (kind === 'drag') mouse('mouseup', at);
    else if (kind === 'held') { if (usesMouse()) click(from, 2); }
    else if (kind === 'swipe') { if (e.timeStamp - time < 50) coast(from, speed, sideways); }
    else if (usesMouse()) click(from, 0);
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
