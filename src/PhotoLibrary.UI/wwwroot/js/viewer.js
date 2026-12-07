// Helper of the photo viewer (PhotoViewer.razor). It does what only a browser can do, and nothing else:
//  1. keys: Left / Right = previous / next, Esc = close, Delete = move to trash (Left / Right stay with a video that
//     has the focus: Chrome uses them to jump 5 seconds). While a question dialog is open, none of the keys work here;
//  2. swipe left / right on a touch screen = next / previous. On a video it works on the picture, but not on the
//     control bar at the bottom of the video (a finger that goes down there drags the seek bar or the volume), and not
//     in fullscreen (the video has its own controls there);
//  3. keeps the page behind from scrolling, and the keyboard focus inside the viewer;
//  4. loads the pictures before and after the shown one in the background;
//  5. tells the page when a picture or video could not be loaded (a class "failed" on its stage);
//  6. while open, stops the browser from restoring scroll positions by itself (see "scrollRestoration" below).

const SWIPE_MIN_PX = 50;

// The control bar of a video (play, seek bar, volume) sits at the bottom of the video's box. Chrome's bar is roughly 48 to
// 56 px high; this is a bit more, to be safe. A finger that goes down inside this zone belongs to the video, not to a
// swipe. Browsers differ and the bar hides itself while the video plays, so the owner tests this number on the real phone.
const VIDEO_CONTROLS_PX = 64;
const SCROLL_KEYS = new Set(['ArrowUp', 'ArrowDown', 'PageUp', 'PageDown', 'Home', 'End']);

// Starts. dotNet = the PhotoViewer component, root = the viewer element. Returns an object with preload() and dispose().
export function start(dotNet, root) {
    let swipe = null; // where a finger went down: { x, y, id }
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
                keepFocusInside(event);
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
    function keepFocusInside(event) {
        const focusable = [...root.querySelectorAll('button, a[href], video[controls]')].filter(element => !element.disabled);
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

    // ---- Swipe ----
    // Pointer events with touch (and pen). The mouse does not swipe. CSS has touch-action: none on the viewer, so the
    // browser does not scroll or zoom the page while a finger moves.
    const onPointerDown = event => {
        // (A finger on the question dialog is not a swipe either.)
        if (event.pointerType === 'mouse' || !event.isPrimary || event.target.closest?.('dialog')
            || document.fullscreenElement || isOnVideoControls(event)) {
            swipe = null;
            return;
        }
        swipe = { x: event.clientX, y: event.clientY, id: event.pointerId };
    };
    // True when the finger went down on a video, in the bottom zone where its control bar is.
    const isOnVideoControls = event => {
        if (!(event.target instanceof HTMLVideoElement)) {
            return false;
        }
        return event.clientY > event.target.getBoundingClientRect().bottom - VIDEO_CONTROLS_PX;
    };
    const onPointerUp = event => {
        if (!swipe || swipe.id !== event.pointerId) {
            return;
        }
        const dx = event.clientX - swipe.x;
        const dy = event.clientY - swipe.y;
        swipe = null;
        // Far enough, and more sideways than up or down.
        if (Math.abs(dx) >= SWIPE_MIN_PX && Math.abs(dx) > Math.abs(dy) * 1.5) {
            dotNet.invokeMethodAsync(dx < 0 ? 'OnNext' : 'OnPrevious');
        }
    };
    const onPointerCancel = () => { swipe = null; };
    root.addEventListener('pointerdown', onPointerDown);
    root.addEventListener('pointerup', onPointerUp);
    root.addEventListener('pointercancel', onPointerCancel);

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
            root.removeEventListener('pointerdown', onPointerDown);
            root.removeEventListener('pointerup', onPointerUp);
            root.removeEventListener('pointercancel', onPointerCancel);
            root.removeEventListener('wheel', onWheel);
            root.removeEventListener('error', onError, true);
            preloaded.clear();
            history.scrollRestoration = savedRestoration;
        },
    };
}
