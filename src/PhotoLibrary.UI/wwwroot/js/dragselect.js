// The finger in the photo grid of the phone app (task 5.1g): a long press starts selecting, dragging on selects a range, and near the top or bottom edge
// the page scrolls by itself. Which photos are selected is decided in SelectionState.cs; this file only says which photo is under the finger.
//
// Normal scrolling must stay as fast as it is (trial 5.1a): the listener that may stop the scrolling is added only when the long press has happened,
// and taken away when the finger goes up. Before that there are only passive listeners, which the browser never waits for.
// There is no vibration code: Android's WebView vibrates by itself at a long press, at the same moment.

export const LONG_PRESS_MS = 500;
export const MOVE_LIMIT = 10;  // px: a finger that moved this far before the long press scrolls the page
export const EDGE_ZONE = 64;   // px: this near to the top or bottom bar the page scrolls by itself
export const SLOWEST = 120;    // px per second at the inner side of the zone
export const FASTEST = 1800;   // px per second at the bar, and beyond it

export function movedTooFar(dx, dy) {
    return Math.hypot(dx, dy) >= MOVE_LIMIT;
}

// How fast the page scrolls with the finger at height y, in px per second: 0 in the middle, less than 0 = up. top and bottom = where the bars end.
export function edgeSpeed(y, top, bottom) {
    const zone = Math.min(EDGE_ZONE, (bottom - top) / 3); // a phone on its side: a middle part must be left
    const speed = depth => {
        const share = Math.min(1, depth / zone);
        return SLOWEST + (FASTEST - SLOWEST) * share * share;
    };
    if (y < top + zone) {
        return -speed(top + zone - y);
    }
    return y > bottom - zone ? speed(y - (bottom - zone)) : 0;
}

// How much of this step may be scrolled. A part with no photos yet may come to the edge of the screen but not onto it: what was not seen is never
// selected. gaps = the unloaded parts ({ top, bottom }) in the order of the page; the ones behind the finger do not count.
export function allowedStep(step, y, top, bottom, gaps) {
    if (step > 0) {
        const next = gaps.find(gap => gap.bottom > y);
        return next ? Math.min(step, Math.max(0, next.top - bottom)) : step;
    }
    const next = gaps.filter(gap => gap.top < y).pop();
    return next ? Math.max(step, Math.min(0, next.bottom - top)) : step;
}

// The number of the box ({ left, top, right, bottom }) that is nearest to a point. -1: there is none.
export function nearest(boxes, x, y) {
    let best = -1;
    let least = Infinity;
    boxes.forEach((box, index) => {
        const dx = Math.max(box.left - x, 0, x - box.right);
        const dy = Math.max(box.top - y, 0, y - box.bottom);
        const distance = dx * dx + dy * dy;
        if (distance < least) {
            least = distance;
            best = index;
        }
    });
    return best;
}

// Watches the fingers in the grid. offered() = photos can be selected now.
// start(id) = the long press (gives a promise: may the drag go on?), move(id) = another photo is under the finger (promise), end() = the drag is over.
export function createDragSelect(root, { offered, start, move, end }) {
    let press = null;      // a finger is down and may become a long press: { x, y, id, timer }
    let drag = null;       // { x, y, sent, busy, frame, time }
    let holding = false;   // the page must not scroll and no click may come until all fingers are up

    const cellAt = target => target?.closest?.('[data-asset]');

    // The part of the screen between the bars.
    const view = () => ({
        top: document.querySelector('.selection-bar')?.getBoundingClientRect().bottom ?? 0,
        bottom: document.querySelector('[data-bottom-bar]')?.getBoundingClientRect().top ?? window.innerHeight,
    });

    // The photo under the finger. In a gap or on a month title: the nearest one.
    function photoAt(x, y) {
        const under = cellAt(document.elementFromPoint(x, y));
        if (under && root.contains(under)) {
            return under;
        }
        const blocks = [...root.querySelectorAll('.month-cells')];
        const block = blocks[nearest(blocks.map(element => element.getBoundingClientRect()), x, y)];
        const cells = block ? [...block.children] : [];
        return cells[nearest(cells.map(element => element.getBoundingClientRect()), x, y)];
    }

    function cancelPress() {
        if (press) {
            clearTimeout(press.timer);
            press = null;
            root.removeEventListener('touchmove', onEarlyMove);
        }
    }

    function stopHolding() {
        holding = false;
        root.removeEventListener('touchmove', onMove);
        root.removeEventListener('touchend', onEnd);
        root.removeEventListener('touchcancel', onEnd);
    }

    // The drag is over; the range stays selected.
    function finish() {
        if (!drag) {
            return;
        }
        cancelAnimationFrame(drag.frame);
        report(true);
        drag = null;
        end();
    }

    // Tells which photo is under the finger, only when it is another one, and never a second time before the first was answered.
    function report(last) {
        const { top, bottom } = view();
        const x = Math.min(Math.max(drag.x, 0), window.innerWidth - 1);
        const y = Math.min(Math.max(drag.y, top + 1), bottom - 1); // on a bar: the photo next to the bar
        const id = photoAt(x, y)?.getAttribute('data-asset');
        if (!id || id === drag.sent || (drag.busy && !last)) {
            return;
        }
        const mine = drag;
        mine.sent = id;
        mine.busy = true;
        const answered = () => {
            mine.busy = false;
        };
        move(id).then(answered, answered);
    }

    function frame(now) {
        const seconds = Math.min(0.05, (now - drag.time) / 1000); // after a slow frame the page must not jump
        drag.time = now;
        const { top, bottom } = view();
        const speed = edgeSpeed(drag.y, top, bottom);
        if (speed) {
            const gaps = [...root.querySelectorAll('.month-placeholder, [data-rest]')].map(element => element.getBoundingClientRect());
            const step = allowedStep(speed * seconds, drag.y, top, bottom, gaps);
            if (step) {
                window.scrollBy({ top: step, behavior: 'instant' });
            }
        }
        report(false);
        drag.frame = requestAnimationFrame(frame);
    }

    function onLongPress() {
        const { x, y, id } = press;
        cancelPress();
        holding = true;
        root.addEventListener('touchmove', onMove, { passive: false });
        root.addEventListener('touchend', onEnd, { passive: false });
        root.addEventListener('touchcancel', onEnd);
        const mine = drag = { x, y, sent: id, busy: false, frame: 0, time: performance.now() };
        mine.frame = requestAnimationFrame(frame);
        const refused = () => {
            if (drag === mine) {
                cancelAnimationFrame(mine.frame);
                drag = null;
            }
        };
        start(id).then(ok => ok || refused(), refused);
    }

    const onStart = event => {
        if (event.touches.length > 1) {
            cancelPress(); // two fingers are not a long press, and a second finger ends the drag
            finish();
            return;
        }
        finish(); // this is the only finger: whatever was before is over, also when its end was never told
        stopHolding();
        const cell = cellAt(event.target);
        if (offered() && cell && root.contains(cell)) {
            cancelPress();
            const { clientX: x, clientY: y } = event.touches[0];
            press = { x, y, id: cell.getAttribute('data-asset'), timer: setTimeout(onLongPress, LONG_PRESS_MS) };
            root.addEventListener('touchmove', onEarlyMove, { passive: true });
        }
    };

    function onEarlyMove(event) {
        if (press && movedTooFar(event.touches[0].clientX - press.x, event.touches[0].clientY - press.y)) {
            cancelPress();
        }
    }

    function onMove(event) {
        if (event.cancelable) {
            event.preventDefault(); // the page stays where it is
        }
        if (drag) {
            drag.x = event.touches[0].clientX;
            drag.y = event.touches[0].clientY;
        }
    }

    function onEnd(event) {
        if (event.cancelable) {
            event.preventDefault(); // no click after a long press: it would take the photo out again
        }
        finish();
        if (event.type === 'touchcancel' || event.touches.length === 0) {
            stopHolding();
        }
    }

    // A later WebView must not show a menu for the picture under the finger.
    const onMenu = event => {
        if (press || holding) {
            event.preventDefault();
        }
    };
    const onInterrupted = () => { // the screen was turned, or another app is in front (a phone call)
        cancelPress();
        finish();
    };

    document.addEventListener('touchstart', onStart, { passive: true });
    document.addEventListener('touchend', cancelPress, { passive: true });
    document.addEventListener('touchcancel', cancelPress, { passive: true });
    root.addEventListener('contextmenu', onMenu);
    window.addEventListener('resize', onInterrupted);
    document.addEventListener('visibilitychange', onInterrupted);

    return {
        // Photos came or left: the same photo under the finger may mean another range now.
        gridChanged() {
            if (drag) {
                drag.sent = null;
            }
        },

        dispose() {
            cancelPress();
            if (drag) {
                cancelAnimationFrame(drag.frame);
                drag = null;
            }
            stopHolding();
            document.removeEventListener('touchstart', onStart);
            document.removeEventListener('touchend', cancelPress);
            document.removeEventListener('touchcancel', cancelPress);
            root.removeEventListener('contextmenu', onMenu);
            window.removeEventListener('resize', onInterrupted);
            document.removeEventListener('visibilitychange', onInterrupted);
        },
    };
}
