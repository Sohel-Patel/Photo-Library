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
//     tap has followed (a double tap is for the zoom, and leaves the bar alone). The rules are in viewer-zoom.js;
//  8. zoom of the shown photo (task 3.3f-2): pinch with two fingers, double tap / double click, Ctrl + wheel (a laptop trackpad pinch
//     sends it too). While zoomed, one finger (or the mouse) pans the picture and the swipe is off; the arrow keys and buttons still
//     change the item, and the zoom goes back to 1x when the item changes, the window is resized or the viewer closes. When the zoom
//     goes past what the 1,920 px preview can show, the sharper picture (the original, data-src of .viewer-sharp) is loaded and fades in.

import {
    DOUBLE_TAP_MS, MAX_ZOOM, MIN_ZOOM, clamp, clampPan, doubleTapZoom, fitBox, isDoubleTap, isTap, pinch, settle, sharpNeeded,
    wheelFactor, zoomAround,
} from './viewer-zoom.js';

const LOCK_PX = 10;            // the finger must move this far before it is clear if it goes sideways or up / down
const COMMIT_FRACTION = 0.25;   // a swipe of this part of the width (or more) goes to the next item
const FLICK_PX_PER_MS = 0.35;   // ...and so does a quick flick (this fast, and at least FLICK_MIN_PX long)
const FLICK_MIN_PX = 40;
const SLIDE_MS = 260;           // the slide to the next item (shorter when the finger has gone most of the way)
const SPRING_MS = 220;          // the way back after a short swipe
const ZOOM_MS = 220;            // a double tap zooms in or out in this time (no animation with "reduced motion")
const PAN_START_PX = 6;         // a zoomed picture follows one finger only after it moved this far (a tap that wobbles does not move it)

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
            resetZoom(); // another item: it starts at normal size, with no animation
        } else if (isZoomed() && !slideAt(0)?.querySelector(':scope > .viewer-zoom')?.style.transform) {
            applyZoom(zoom, false); // Blazor made the zoom layer again: it gets its transform back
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
        // (A zoomed picture is panned, not swiped: the zoom code below handles the finger.)
        if (event.pointerType === 'mouse' || busy || event.target.closest?.('dialog')
            || document.fullscreenElement || isOnVideoControls(event) || isZoomed()) {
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

    // A double tap (or double click) at a point of the screen: zooms in around it, or back to normal size. On something that cannot
    // zoom (a video, a photo with no picture yet) it does nothing. The bar stays as it is.
    function doubleTap(clientX, clientY) {
        const target = zoomTarget();
        if (target) {
            applyZoom(doubleTapZoom(zoom, target.area, target.box, clientX - target.rect.left, clientY - target.rect.top), true);
        }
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
            doubleTap(event.clientX, event.clientY);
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
    // Ctrl + wheel zooms the photo (see "Zoom" below). Always stopped here, so the browser's own page zoom never changes.
    const onWheel = event => {
        event.preventDefault();
        if (event.ctrlKey) {
            zoomWithWheel(event);
        }
    };
    root.addEventListener('wheel', onWheel, { passive: false });

    // ---- A picture or video that cannot be loaded ----
    // "error" does not bubble, so it is caught on the way down (capture). The sharper picture (the original) is not part of this:
    // when it fails (an error, a link that ran out) the preview simply stays, and the photo is not marked as failed.
    const onError = event => {
        const stage = event.target.closest?.('.viewer-stage');
        if (stage && !event.target.classList?.contains('viewer-sharp') && (event.target instanceof HTMLImageElement || event.target instanceof HTMLVideoElement)) {
            stage.classList.add('failed');
        }
    };
    root.addEventListener('error', onError, true);

    // ---- A preview that has loaded fades in (task 4.3a) ----
    // This was an inline onload="..." attribute on the <img>; the Content-Security-Policy forbids inline event handlers. "load" does not
    // bubble either, so it is caught on the way down. A preview that was already loaded before this code started (cached) is marked now.
    const onPreviewLoad = event => {
        if (event.target instanceof HTMLImageElement && event.target.classList.contains('viewer-preview')) {
            event.target.classList.add('loaded');
        }
    };
    root.addEventListener('load', onPreviewLoad, true);
    for (const image of root.querySelectorAll('img.viewer-preview')) {
        if (image.complete && image.naturalWidth > 0) {
            image.classList.add('loaded');
        }
    }

    // ---- Zoom (task 3.3f-2) ----
    // Only the shown PHOTO zooms: the pictures of its slide lie in a .viewer-zoom layer, and this code writes that layer's transform
    // (Blazor never writes a style on it). A video, a photo with no picture yet and the neighbour slides have no zoom.
    // zoom = { s, x, y }: the layer is drawn with  translate(x px, y px) scale(s). The maths are in viewer-zoom.js (tested without a page).
    // Two fingers pinch; one finger (or the mouse) pans a zoomed picture, and stops at its edges; the swipe is off while zoomed.
    let zoom = { s: 1, x: 0, y: 0 };
    const touches = new Map(); // the fingers that are down on the picture: pointerId -> { x, y } (client pixels)
    let pinching = null;       // { ids, start, target, rect, center }
    let panning = null;        // { id, pointerX, pointerY, zoomX, zoomY, started, target }

    const isZoomed = () => zoom.s > MIN_ZOOM + 0.001;

    // What the zoom needs to know about the shown slide, or null when it cannot zoom: the picture area, how big the picture is on
    // it at 1x (a "contain" fit of the shape of the loaded picture), and where the area is on the screen.
    function zoomTarget() {
        const stage = slideAt(0);
        const layer = stage?.querySelector(':scope > .viewer-zoom');
        const image = layer && [...layer.querySelectorAll('img:not(.viewer-sharp)')].reverse().find(candidate => candidate.naturalWidth > 0);
        if (!image) {
            return null;
        }
        const area = { width: stage.clientWidth, height: stage.clientHeight };
        return { stage, layer, area, box: fitBox(area, image.naturalWidth, image.naturalHeight), naturalWidth: image.naturalWidth, rect: stage.getBoundingClientRect() };
    }

    // Draws the zoom: instantly while fingers move the picture, or in ZOOM_MS (a double tap, the spring back after a pinch).
    function applyZoom(next, animate) {
        zoom = next;
        const layer = slideAt(0)?.querySelector(':scope > .viewer-zoom');
        if (layer) {
            const atRest = zoom.s === 1 && zoom.x === 0 && zoom.y === 0;
            layer.style.transition = animate && !reduceMotion.matches ? `transform ${ZOOM_MS}ms ease-out` : 'none';
            layer.style.transform = atRest ? '' : `translate(${zoom.x}px, ${zoom.y}px) scale(${zoom.s})`;
        }
        if (isZoomed()) {
            root.dataset.zoomed = 'true';
            loadSharpPicture();
        } else {
            delete root.dataset.zoomed;
        }
    }

    // Back to normal size at once (another item is shown, the window changed size). Every layer: the one that was zoomed may be a neighbour now.
    function resetZoom() {
        zoom = { s: 1, x: 0, y: 0 };
        pinching = null;
        panning = null;
        touches.clear();
        for (const layer of root.querySelectorAll('.viewer-zoom')) {
            layer.style.transition = 'none';
            layer.style.transform = '';
        }
        delete root.dataset.zoomed;
        delete root.dataset.panning;
    }

    // The sharper picture: when the zoom would stretch the preview past its own pixels, the original is loaded (once per shown photo) and
    // fades in on top of the preview. It has no src until now, so nothing is downloaded when nobody zooms. If it cannot be loaded or
    // decoded, the preview stays.
    function loadSharpPicture() {
        const sharp = slideAt(0)?.querySelector('.viewer-sharp');
        if (!sharp || sharp.dataset.asked) {
            return;
        }
        const target = zoomTarget();
        if (!target || !sharpNeeded(zoom.s, target.box.width, window.devicePixelRatio, target.naturalWidth)) {
            return;
        }
        sharp.dataset.asked = String(Math.round(performance.now()));
        sharp.src = sharp.dataset.src;
        sharp.decode().then(() => {
            sharp.dataset.loaded = String(Math.round(performance.now()));
            sharp.classList.add('loaded');
        }).catch(() => {
            // The preview stays. (No "failed" mark: see onError.)
        });
    }

    // Ctrl + wheel: zoom around the mouse pointer, from 1x to the most.
    function zoomWithWheel(event) {
        const target = busy ? null : zoomTarget();
        if (!target) {
            return;
        }
        const scale = clamp(zoom.s * wheelFactor(event.deltaY, event.deltaMode), MIN_ZOOM, MAX_ZOOM);
        if (scale !== zoom.s) {
            const x = event.clientX - target.rect.left;
            const y = event.clientY - target.rect.top;
            applyZoom(clampPan(zoomAround(zoom, scale < MIN_ZOOM + 0.001 ? MIN_ZOOM : scale, x, y), target.area, target.box), false);
        }
    }

    const centreOf = (a, b, rect) => ({
        centerX: (a.x + b.x) / 2 - rect.left,
        centerY: (a.y + b.y) / 2 - rect.top,
        distance: Math.max(1, Math.hypot(a.x - b.x, a.y - b.y)),
    });

    // A pinch starts when the second finger goes down on a picture that can zoom. What the first finger did (a swipe) is over.
    function beginPinch() {
        const target = zoomTarget();
        if (!target) {
            return;
        }
        panning = null;
        const [first, second] = [...touches.entries()];
        pinching = {
            ids: [first[0], second[0]],
            start: { zoom: { ...zoom }, ...centreOf(first[1], second[1], target.rect) },
            target,
            rect: target.rect,
            center: centreOf(first[1], second[1], target.rect),
        };
    }

    function beginPan(id, x, y, started, target) {
        panning = { id, pointerX: x, pointerY: y, zoomX: zoom.x, zoomY: zoom.y, started, target };
    }

    function endPan() {
        if (panning) {
            try {
                root.releasePointerCapture(panning.id);
            } catch {
                // Not captured, or the pointer is gone.
            }
        }
        panning = null;
        delete root.dataset.panning;
    }

    // The fingers lift: the scale goes back inside 1x to the most, around the middle between them, and the picture inside its edges.
    function endPinch() {
        const finished = pinching;
        pinching = null;
        applyZoom(settle(zoom, finished.target.area, finished.target.box, finished.center.centerX, finished.center.centerY), true);
        const rest = [...touches.entries()][0];
        if (rest && isZoomed()) {
            beginPan(rest[0], rest[1].x, rest[1].y, true, finished.target); // a finger that stays down goes on as a pan
        }
    }

    const notAZoomTarget = target => !!target.closest?.('button, a, dialog, video, .viewer-bar, .viewer-nav, .viewer-note, .viewer-error');

    const onZoomDown = event => {
        if ((event.pointerType === 'mouse' && event.button !== 0) || busy || document.querySelector('dialog[open]')
            || document.fullscreenElement || notAZoomTarget(event.target)) {
            return;
        }
        if (event.pointerType === 'mouse') {
            // The mouse only pans (a click and the double click are in the tap code, the wheel is above).
            const target = isZoomed() ? zoomTarget() : null;
            if (target) {
                beginPan(event.pointerId, event.clientX, event.clientY, false, target);
            }
            return;
        }
        touches.set(event.pointerId, { x: event.clientX, y: event.clientY });
        if (touches.size === 2 && !pinching) {
            drag = null; // (the swipe code has sent the picture back already when the second finger went down)
            beginPinch();
        } else if (touches.size === 1 && isZoomed()) {
            const target = zoomTarget();
            if (target) {
                beginPan(event.pointerId, event.clientX, event.clientY, false, target);
            }
        }
    };

    const onZoomMove = event => {
        if (touches.has(event.pointerId)) {
            touches.set(event.pointerId, { x: event.clientX, y: event.clientY });
        }
        if (pinching && pinching.ids.includes(event.pointerId)) {
            const now = centreOf(touches.get(pinching.ids[0]), touches.get(pinching.ids[1]), pinching.rect);
            pinching.center = now;
            applyZoom(pinch(pinching.start, now), false);
            return;
        }
        if (panning && panning.id === event.pointerId) {
            if (!panning.started) {
                if (Math.hypot(event.clientX - panning.pointerX, event.clientY - panning.pointerY) < PAN_START_PX) {
                    return;
                }
                panning.started = true;
                panning.pointerX = event.clientX; // from here on: no jump
                panning.pointerY = event.clientY;
                if (event.pointerType === 'mouse') {
                    root.dataset.panning = 'true';
                    try {
                        root.setPointerCapture(event.pointerId);
                    } catch {
                        // The pointer is gone already.
                    }
                }
                return;
            }
            const { area, box } = panning.target;
            applyZoom(clampPan({ s: zoom.s, x: panning.zoomX + event.clientX - panning.pointerX, y: panning.zoomY + event.clientY - panning.pointerY }, area, box), false);
        }
    };

    const onZoomEnd = event => {
        touches.delete(event.pointerId);
        if (panning && panning.id === event.pointerId) {
            endPan();
        }
        if (pinching && pinching.ids.includes(event.pointerId)) {
            endPinch();
        }
    };
    root.addEventListener('pointerdown', onZoomDown);
    root.addEventListener('pointermove', onZoomMove);
    root.addEventListener('pointerup', onZoomEnd);
    root.addEventListener('pointercancel', onZoomEnd);

    // A new size of the window (the phone is turned): the picture goes back to normal size, so it cannot be left outside its edges.
    const resizeObserver = new ResizeObserver(() => {
        if (isZoomed() || pinching) {
            resetZoom();
        }
    });
    resizeObserver.observe(root);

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
            root.removeEventListener('load', onPreviewLoad, true);
            root.removeEventListener('pointerdown', onZoomDown);
            root.removeEventListener('pointermove', onZoomMove);
            root.removeEventListener('pointerup', onZoomEnd);
            root.removeEventListener('pointercancel', onZoomEnd);
            resizeObserver.disconnect();
            resetZoom();
            preloaded.clear();
            history.scrollRestoration = savedRestoration;
        },
    };
}
