// Helper of the photo viewer (PhotoViewer.razor). It does what only a browser can do, and nothing else:
//  1. keys: Left / Right = previous / next, Esc = close, Delete = move to trash (Left / Right stay with a video that
//     has the focus: Chrome uses them to jump 5 seconds). While a question dialog is open, none of the keys work here;
//  2. swipe left / right on a touch screen: the slides (the shown item and its neighbours) follow the finger; on release they
//     slide on to the next / previous item, or spring back when the swipe was short and slow. At the first / last item the
//     picture only stretches a little (rubber band). A move up or down, or a second finger, ends the drag. On a video it
//     works on the picture, but not on the control bar at the bottom of the video (a finger that goes down there drags the
//     seek bar or the volume), and not in fullscreen (the video has its own controls there). With "prefers-reduced-motion"
//     nothing moves: the swipe only changes the item;
//  3. keeps the page behind from scrolling, and the keyboard focus inside the viewer;
//  4. loads the pictures before and after the shown one in the background;
//  5. tells the page when a picture or video could not be loaded (a class "failed" on its stage);
//  6. while open, stops the browser from restoring scroll positions by itself (see "scrollRestoration" below);
//  7. a single tap (finger or mouse) on the picture hides or shows the bar: the page is told 300 ms after the tap, when no second
//     tap has followed (a double tap is for the zoom of task 3.3f-2, and leaves the bar alone). The rules are in viewer-zoom.js.

import { DOUBLE_TAP_MS, isDoubleTap, isTap } from './viewer-zoom.js';

const LOCK_PX = 10;            // the finger must move this far before it is clear if it goes sideways or up / down
const COMMIT_FRACTION = 0.25;   // a swipe of this part of the width (or more) goes to the next item
const FLICK_PX_PER_MS = 0.35;   // ...and so does a quick flick (this fast, and at least FLICK_MIN_PX long)
const FLICK_MIN_PX = 40;
const SLIDE_MS = 260;           // the slide to the next item (shorter when the finger has gone most of the way)
const SPRING_MS = 220;          // the way back after a short swipe

// The control bar of a video (play, seek bar, volume) sits at the bottom of the video's box. Chrome's bar is roughly 48 to
// 56 px high; this is a bit more, to be safe. A finger that goes down inside this zone belongs to the video, not to a
// swipe. Browsers differ and the bar hides itself while the video plays, so the owner tests this number on the real phone.
const VIDEO_CONTROLS_PX = 64;
const SCROLL_KEYS = new Set(['ArrowUp', 'ArrowDown', 'PageUp', 'PageDown', 'Home', 'End']);

// Starts. dotNet = the PhotoViewer component, root = the viewer element. Returns an object with preload() and dispose().
export function start(dotNet, root) {
    let focusAfterShow = null; // 'first' | 'last': Tab was pressed while the bar was hidden; focus its button when it shows
    const preloaded = new Map(); // url -> Image, so a picture is asked for once (and kept while the viewer is open)

    // Closing goes through history.back(). The browser would then put the page back to the scroll position it saved for
    // the grid entry, sometimes a moment AFTER the grid scrolled to the last photo shown. So while the viewer is open the
    // browser does not restore scroll positions by itself (set back to what it was when the viewer is disposed).
    const savedRestoration = history.scrollRestoration;
    history.scrollRestoration = 'manual';

    // The keyboard goes into the viewer at once.
    root.focus({ preventScroll: true });

    // ---- Keys ----
    const onKeyDown = event => {
        if (event.defaultPrevented || event.ctrlKey || event.metaKey || event.altKey) {
            return;
        }
        // A question ("Move to trash?") is open: its keys are the browser's (Esc = Cancel, Tab stays inside the dialog).
        // Esc must close only the question, not the viewer.
        if (document.querySelector('dialog[open]')) {
            return;
        }
        const onVideo = event.target instanceof HTMLVideoElement;
        const onControl = onVideo || event.target instanceof HTMLButtonElement || event.target instanceof HTMLAnchorElement;

        switch (event.key) {
            case 'Escape':
                event.preventDefault();
                dotNet.invokeMethodAsync('OnCloseRequested');
                break;
            case 'Delete':
                event.preventDefault();
                dotNet.invokeMethodAsync('OnDeleteRequested');
                break;
            case 'ArrowLeft':
                if (!onVideo) {
                    event.preventDefault();
                    dotNet.invokeMethodAsync('OnPrevious');
                }
                break;
            case 'ArrowRight':
                if (!onVideo) {
                    event.preventDefault();
                    dotNet.invokeMethodAsync('OnNext');
                }
                break;
            case 'Tab':
                if (root.dataset.controlsHidden === 'true') {
                    // The bar is hidden (and inert): Tab shows it, and the focus goes to its first (Shift+Tab: last) button
                    // as soon as the page has drawn it (the observer below).
                    event.preventDefault();
                    focusAfterShow = event.shiftKey ? 'last' : 'first';
                    dotNet.invokeMethodAsync('OnShowControls');
                } else {
                    keepFocusInside(event);
                }
                break;
            case ' ':
                if (!onControl) {
                    event.preventDefault(); // would scroll the page behind
                }
                break;
            default:
                if (SCROLL_KEYS.has(event.key) && !onVideo) {
                    event.preventDefault();
                }
        }
    };
    document.addEventListener('keydown', onKeyDown);

    // Tab goes round inside the viewer: the page behind is not reachable.
    // The things Tab can reach: not disabled, on the screen (a hidden arrow button has no box), and not inside the hidden (inert) bar.
    const focusableElements = () => [...root.querySelectorAll('button, a[href], video[controls]')]
        .filter(element => !element.disabled && element.getClientRects().length > 0 && !element.closest('[inert]'));

    function keepFocusInside(event) {
        const focusable = focusableElements();
        if (focusable.length === 0) {
            event.preventDefault();
            return;
        }
        const first = focusable[0];
        const last = focusable[focusable.length - 1];
        const active = document.activeElement;
        if (event.shiftKey && (active === first || active === root)) {
            event.preventDefault();
            last.focus();
        } else if (!event.shiftKey && (active === last || !root.contains(active))) {
            event.preventDefault();
            first.focus();
        }
    }

    // ---- Swipe: the row of slides follows the finger ----
    // The page draws three slides: the shown item (data-slot 0) and its neighbours (-1 before, +1 after), when they are loaded.
    // This code is the only one that moves them: it writes a "transform" on each slide (Blazor never writes a style on a slide),
    // and a MutationObserver puts them right again whenever Blazor changes the slides, in the same frame (no flicker).
    // Pointer events with touch (and pen). The mouse does not swipe. CSS has touch-action: none on the viewer, so the browser
    // does not scroll or zoom the page while a finger moves: a vertical movement or a second finger (pinch) just ends the drag.
    let drag = null;        // the finger that is down: { id, x, y, locked: null | 'x', samples: [{ t, x }] }
    let offset = 0;         // how far the whole row is moved from its rest place, in px
    let transition = 'none'; // the CSS transition of the slides while a slide or spring-back runs
    let busy = false;       // a slide or a spring-back is running: new touches wait
    let gesture = 0;        // goes up whenever a running slide or spring-back must be forgotten
    let currentId = root.dataset.current;
    const reduceMotion = window.matchMedia('(prefers-reduced-motion: reduce)');

    const slides = () => root.querySelectorAll(':scope > .viewer-stage');
    const slideAt = slot => root.querySelector(`:scope > .viewer-stage[data-slot="${slot}"]`);

    // Puts every slide in its place: 100% of its width per slot, plus the finger's offset.
    function layout() {
        for (const slide of slides()) {
            const slot = Number(slide.dataset.slot);
            slide.style.transition = transition;
            slide.style.transform = `translate3d(calc(${slot * 100}% + ${offset}px), 0, 0)`;
        }
    }

    // Blazor changed the slides (another item is shown, a neighbour arrived): the row is at rest again, whatever it was doing.
    const observer = new MutationObserver(() => {
        if (root.dataset.current !== currentId) {
            currentId = root.dataset.current;
            gesture++;
            offset = 0;
            transition = 'none';
            busy = false;
            drag = null;
        }
        layout();

        // The bar was hidden or shown (a tap, or the Tab key).
        if (root.dataset.controlsHidden === 'true') {
            focusAfterShow = null;
            if (root.contains(document.activeElement) && document.activeElement.closest('[inert]')) {
                root.focus({ preventScroll: true }); // the focus was on a button that is hidden now
            }
        } else if (focusAfterShow) {
            const focusable = focusableElements();
            (focusAfterShow === 'last' ? focusable[focusable.length - 1] : focusable[0])?.focus();
            focusAfterShow = null;
        }
    });
    observer.observe(root, { childList: true, subtree: true, attributes: true, attributeFilter: ['data-slot', 'data-current', 'data-controls-hidden'] });
    layout();

    // A pull towards a place where there is no slide: it follows the finger with resistance (like a rubber band).
    const rubber = dx => {
        const reach = root.clientWidth * 0.5;
        return Math.sign(dx) * (1 - 1 / ((Math.abs(dx) * 0.55) / reach + 1)) * reach;
    };

    const wait = ms => new Promise(resolve => setTimeout(resolve, ms));
    const frame = () => new Promise(resolve => requestAnimationFrame(() => resolve()));

    // The row goes back to its rest place (a short or slow swipe, a vertical move, a second finger, the end of the list).
    async function springBack() {
        const token = ++gesture;
        if (offset === 0) {
            busy = false;
            return;
        }
        busy = true;
        offset = 0;
        transition = `transform ${SPRING_MS}ms ease-out`;
        layout();
        await wait(SPRING_MS + 40);
        if (token === gesture) {
            transition = 'none';
            layout();
            busy = false;
        }
    }

    // The row slides on to the neighbour (direction +1 = next, the finger moved left), then the page is told to show it. When
    // the page has shown it, the observer puts the row at rest (the neighbour is now slot 0, so nothing moves on the screen).
    async function slideTo(direction) {
        const token = ++gesture;
        const width = root.clientWidth;
        const target = -direction * width;
        const left = Math.min(1, Math.abs(target - offset) / width);
        const duration = Math.max(120, Math.round(SLIDE_MS * left));
        busy = true;
        offset = target;
        transition = `transform ${duration}ms cubic-bezier(0.2, 0.7, 0.2, 1)`;
        layout();
        await wait(duration + 30);
        if (token !== gesture) {
            return;
        }
        try {
            await dotNet.invokeMethodAsync(direction > 0 ? 'OnNext' : 'OnPrevious');
        } catch {
            // The page is gone.
            return;
        }
        // The page draws in its own time: look twice, one frame apart.
        await frame();
        await frame();
        if (token === gesture) {
            springBack(); // the page did not move on (a page of photos could not be loaded): the old photo comes back
        }
    }

    // True when the finger went down on a video, in the bottom zone where its control bar is.
    const isOnVideoControls = event => {
        if (!(event.target instanceof HTMLVideoElement)) {
            return false;
        }
        return event.clientY > event.target.getBoundingClientRect().bottom - VIDEO_CONTROLS_PX;
    };

    const onPointerDown = event => {
        // A second finger (a pinch) ends a drag that is running.
        if (!event.isPrimary) {
            if (drag) {
                drag = null;
                springBack();
            }
            return;
        }
        // (A finger on the question dialog is not a swipe either.)
        if (event.pointerType === 'mouse' || busy || event.target.closest?.('dialog')
            || document.fullscreenElement || isOnVideoControls(event)) {
            drag = null;
            return;
        }
        drag = { id: event.pointerId, x: event.clientX, y: event.clientY, locked: null, samples: [{ t: event.timeStamp, x: event.clientX }] };
    };

    const onPointerMove = event => {
        if (!drag || drag.id !== event.pointerId) {
            return;
        }
        const dx = event.clientX - drag.x;
        const dy = event.clientY - drag.y;
        if (drag.locked === null) {
            if (Math.hypot(dx, dy) < LOCK_PX) {
                return;
            }
            if (Math.abs(dx) < Math.abs(dy)) {
                drag = null; // up or down: not ours
                return;
            }
            drag.locked = 'x';
            try {
                root.setPointerCapture(event.pointerId);
            } catch {
                // The pointer is gone already.
            }
        }
        drag.samples.push({ t: event.timeStamp, x: event.clientX });
        if (drag.samples.length > 8) {
            drag.samples.shift();
        }
        if (reduceMotion.matches) {
            return; // no moving picture: the swipe only counts when the finger lifts
        }
        offset = slideAt(dx < 0 ? 1 : -1) ? dx : rubber(dx);
        transition = 'none';
        layout();
    };

    const onPointerUp = event => {
        if (!drag || drag.id !== event.pointerId) {
            return;
        }
        const finished = drag;
        drag = null;
        if (finished.locked !== 'x') {
            return; // a tap, or an up / down move
        }
        const dx = event.clientX - finished.x;
        const direction = dx < 0 ? 1 : -1;
        const width = root.clientWidth;
        // Speed over the last 100 ms before the finger lifted (px per ms). A finger that rested before lifting has none.
        const recent = finished.samples.filter(sample => event.timeStamp - sample.t <= 100);
        const first = recent[0];
        const last = recent[recent.length - 1];
        const speed = recent.length > 1 && last.t > first.t ? (last.x - first.x) / (last.t - first.t) : 0;
        const far = Math.abs(dx) >= width * COMMIT_FRACTION;
        const flick = Math.abs(speed) >= FLICK_PX_PER_MS && Math.abs(dx) >= FLICK_MIN_PX && Math.sign(speed) === Math.sign(dx);
        const wanted = far || flick;
        const canGo = root.dataset[direction > 0 ? 'canNext' : 'canPrevious'] === 'true';

        if (wanted && !reduceMotion.matches && slideAt(direction)) {
            slideTo(direction);
            return;
        }
        // No slide to go to (the neighbour is not loaded yet) or no animation wanted: the page goes to the item as soon as it can.
        if (wanted && canGo) {
            dotNet.invokeMethodAsync(direction > 0 ? 'OnNext' : 'OnPrevious');
        }
        springBack();
    };

    const onPointerCancel = event => {
        if (drag && drag.id === event.pointerId) {
            drag = null;
            springBack();
        }
    };
    root.addEventListener('pointerdown', onPointerDown);
    root.addEventListener('pointermove', onPointerMove);
    root.addEventListener('pointerup', onPointerUp);
    root.addEventListener('pointercancel', onPointerCancel);

    // ---- A tap on the picture: hide or show the bar ----
    // A tap is a finger or the mouse button going down and up on the picture, moving less than 10 px and held less than 500 ms.
    // It is NOT a tap on a button, the bar, the arrows, a link, a video (a tap on a video belongs to the video: this code only
    // listens there and never calls preventDefault), a message, or the question dialog. A swipe, a pan or a pinch is not a tap.
    // After a tap the code waits 300 ms: a second tap that starts within 300 ms and 48 px of the first is a double tap (it will
    // zoom, task 3.3f-2) and the bar does not change; otherwise the bar changes when the 300 ms are over.
    let tap = null;     // the finger / mouse button that is down on the picture: { id, x, y, t, moved, second }
    let pending = null; // a first tap that waits to see if a second one follows: { x, y, t, timer }

    const notATapTarget = target => !!target.closest?.('button, a, dialog, video, .viewer-bar, .viewer-nav, .viewer-note, .viewer-error');

    // The waiting first tap counts as a single tap now.
    function flushPending() {
        if (pending) {
            clearTimeout(pending.timer);
            pending = null;
            dotNet.invokeMethodAsync('OnTap');
        }
    }

    function doubleTap() {
        // Task 3.3f-2: zoom in or out here. For now a double tap does nothing, and the bar stays as it is.
    }

    // The tap that is down ends without being a tap (swipe, second finger, cancel): a first tap that waited for it is single.
    function dropTap() {
        const was = tap;
        tap = null;
        if (was?.second) {
            flushPending();
        }
    }

    const onTapDown = event => {
        if (!event.isPrimary) {
            dropTap(); // a second finger: a pinch
            return;
        }
        focusAfterShow = null;
        dropTap();
        if ((event.pointerType === 'mouse' && event.button !== 0) || busy || document.querySelector('dialog[open]')
            || document.fullscreenElement || notATapTarget(event.target)) {
            return;
        }
        let second = false;
        if (pending && isDoubleTap(pending, { x: event.clientX, y: event.clientY, t: event.timeStamp })) {
            clearTimeout(pending.timer); // the decision waits for the end of this second tap
            second = true;
        } else {
            flushPending(); // too late or too far: the first tap was a single one
        }
        tap = { id: event.pointerId, x: event.clientX, y: event.clientY, t: event.timeStamp, moved: false, second };
    };

    const onTapMove = event => {
        if (tap && tap.id === event.pointerId && !isTap(Math.hypot(event.clientX - tap.x, event.clientY - tap.y), 0)) {
            tap.moved = true;
        }
    };

    const onTapUp = event => {
        if (!tap || tap.id !== event.pointerId) {
            return;
        }
        const finished = tap;
        tap = null;
        const movedPx = finished.moved ? Infinity : Math.hypot(event.clientX - finished.x, event.clientY - finished.y);
        if (!isTap(movedPx, event.timeStamp - finished.t)) {
            if (finished.second) {
                flushPending();
            }
            return;
        }
        if (finished.second) {
            pending = null; // its timer was stopped when the second tap went down
            doubleTap();
            return;
        }
        const first = { x: event.clientX, y: event.clientY, t: event.timeStamp };
        pending = { ...first, timer: setTimeout(flushPending, DOUBLE_TAP_MS) };
    };
    root.addEventListener('pointerdown', onTapDown);
    root.addEventListener('pointermove', onTapMove);
    root.addEventListener('pointerup', onTapUp);
    root.addEventListener('pointercancel', dropTap);

    // ---- The page behind does not scroll ----
    // (Not "overflow: hidden" on the page: that removes the scroll bar, so the grid becomes wider, gets other columns
    // and the scroll position jumps.)
    const onWheel = event => event.preventDefault();
    root.addEventListener('wheel', onWheel, { passive: false });

    // ---- A picture or video that cannot be loaded ----
    // "error" does not bubble, so it is caught on the way down (capture).
    const onError = event => {
        const stage = event.target.closest?.('.viewer-stage');
        if (stage && (event.target instanceof HTMLImageElement || event.target instanceof HTMLVideoElement)) {
            stage.classList.add('failed');
        }
    };
    root.addEventListener('error', onError, true);

    return {
        // Loads these pictures in the background (the previews before and after the shown one).
        preload(urls) {
            for (const url of urls) {
                if (!preloaded.has(url)) {
                    const image = new Image();
                    image.decoding = 'async';
                    image.src = url;
                    preloaded.set(url, image);
                }
            }
        },

        dispose() {
            document.removeEventListener('keydown', onKeyDown);
            gesture++; // a slide that is running must not call the page any more
            observer.disconnect();
            root.removeEventListener('pointerdown', onPointerDown);
            root.removeEventListener('pointermove', onPointerMove);
            root.removeEventListener('pointerup', onPointerUp);
            root.removeEventListener('pointercancel', onPointerCancel);
            root.removeEventListener('pointerdown', onTapDown);
            root.removeEventListener('pointermove', onTapMove);
            root.removeEventListener('pointerup', onTapUp);
            root.removeEventListener('pointercancel', dropTap);
            clearTimeout(pending?.timer); // a tap that waits must not tell a viewer that is gone
            pending = null;
            root.removeEventListener('wheel', onWheel);
            root.removeEventListener('error', onError, true);
            preloaded.clear();
            history.scrollRestoration = savedRestoration;
        },
    };
}
