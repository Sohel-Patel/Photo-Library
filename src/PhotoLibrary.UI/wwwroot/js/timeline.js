import { createPainter, clickAction, keyAction, isCheckbox } from './selection.js';
import { createDragSelect } from './dragselect.js';

// Helper of the photo grid (TimelineGrid.razor). It does these things for .NET and nothing else:
//  0. tells which cell was clicked (or opened with Enter / Space), and after the viewer closed, shows that cell again;
//  1. tells which month blocks ([data-month]) and "rest of the month" blocks ([data-rest]) are near the screen
//     (on it, or within one screen above or below it), so .NET loads photos only for those;
//  2. tells how wide the grid is, so .NET can work out the columns and the height of each month.
// The grid's elements come and go as .NET draws them again; a MutationObserver notices that by itself.

// Starts watching. dotNet = the TimelineGrid component, root = the grid element, longPress = a long press starts selecting (the phone app).
// Returns an object with dispose().
export function start(dotNet, root, longPress) {
    // The page can be left before the grid is ready: the element is gone then, and there is nothing to watch.
    if (!(root instanceof Node)) {
        return { dispose() {} };
    }

    const tracked = new Set();
    let scanFrame = 0;
    let widthFrame = 0;
    let lastWidth = -1;

    // ---- Near the screen ----
    // A new element is always reported once when it starts to be watched, so a block that appears already
    // on the screen is reported at once ("rootMargin 100%" = one screen height above and below the screen).
    const intersection = new IntersectionObserver(entries => {
        const changes = entries.map(entry => {
            const isRest = entry.target.hasAttribute('data-rest');
            return {
                key: entry.target.getAttribute(isRest ? 'data-rest' : 'data-month'),
                rest: isRest,
                near: entry.isIntersecting,
            };
        });
        dotNet.invokeMethodAsync('OnVisibility', changes);
    }, { rootMargin: '100% 0px' });

    // Watches the blocks that are new and forgets the ones that are gone.
    function scan() {
        scanFrame = 0;
        const present = new Set(root.querySelectorAll('[data-month], [data-rest]'));
        for (const element of tracked) {
            if (!present.has(element)) {
                intersection.unobserve(element);
                tracked.delete(element);
            }
        }
        for (const element of present) {
            if (!tracked.has(element)) {
                intersection.observe(element);
                tracked.add(element);
            }
        }
    }

    // ---- Selecting (task 5.1) ----
    const painter = createPainter(root);
    let offered = false; // photos can be selected
    const drag = longPress ? createDragSelect(root, {
        offered: () => offered,
        start: id => dotNet.invokeMethodAsync('OnDragStart', id),
        move: id => dotNet.invokeMethodAsync('OnDragTo', id),
        end: () => dotNet.invokeMethodAsync('OnDragEnd'),
    }) : null;

    // Many changes in one frame (a page of 200 photos) make one scan.
    const mutations = new MutationObserver(() => {
        drag?.gridChanged();
        painter.paintAgain(); // before the browser draws: a month that loads again shows its marks at once
        if (!scanFrame) {
            scanFrame = requestAnimationFrame(scan);
        }
    });
    // data-asset: when a photo leaves, Blazor gives its cell to the next photo instead of making a new one.
    mutations.observe(root, { childList: true, subtree: true, attributes: true, attributeFilter: ['data-asset'] });
    scan();

    // ---- Width of the grid ----
    // The real (fractional) width, because the style sheet shares the row in exactly the same way as GridLayout.
    const resize = new ResizeObserver(() => {
        if (!widthFrame) {
            widthFrame = requestAnimationFrame(() => {
                widthFrame = 0;
                const width = root.getBoundingClientRect().width;
                if (Math.abs(width - lastWidth) > 0.01) {
                    lastWidth = width;
                    dotNet.invokeMethodAsync('OnWidth', width);
                }
            });
        }
    });
    resize.observe(root);

    // ---- Opening or selecting a photo ----
    // ONE listener for the whole grid instead of one per cell (a page can have 2,000 cells).
    // A cell is found by its data-asset (the id of the photo).
    // Which rule a click or a key follows is in selection.js.
    let lastCell = null; // the id of the photo that had the focus last: it gets it back after Cancel
    const act = (action, id) => {
        if (action === 'open') {
            dotNet.invokeMethodAsync('OnOpen', id);
        } else if (action) {
            dotNet.invokeMethodAsync('OnSelect', id, action === 'range');
        }
    };
    const onClick = event => {
        const cell = event.target.closest('[data-asset]');
        if (cell && root.contains(cell)) {
            const box = cell.getBoundingClientRect();
            // Older browsers do not say what kind of pointer it was: then a screen with a mouse counts as a mouse.
            const mouse = event.pointerType ? event.pointerType === 'mouse' : matchMedia('(hover: hover)').matches;
            const checkbox = isCheckbox(event.clientX - box.left, event.clientY - box.top, mouse);
            act(clickAction({ offered, on: painter.on, checkbox, shift: event.shiftKey }), cell.getAttribute('data-asset'));
        }
    };
    // Enter opens a focused cell, Space selects it (the cell is a button for the keyboard).
    const onKeyDown = event => {
        if ((event.key === 'Enter' || event.key === ' ') && event.target.hasAttribute?.('data-asset')) {
            event.preventDefault(); // Space would scroll the page
            act(keyAction({ offered, on: painter.on, key: event.key, shift: event.shiftKey, repeat: event.repeat }),
                event.target.getAttribute('data-asset'));
        }
    };
    const onFocusIn = event => {
        lastCell = event.target.getAttribute?.('data-asset') ?? lastCell;
    };
    // Esc and Delete work wherever the focus is, but only in selection mode, and not under a question (it has its own Esc).
    const onPageKey = event => {
        if ((event.key === 'Escape' || event.key === 'Delete') && painter.on && !event.repeat
            && !document.querySelector('dialog[open]') && !event.target.closest?.('input, textarea, select')) {
            event.preventDefault();
            dotNet.invokeMethodAsync('OnSelectionKey', event.key);
        }
    };
    root.addEventListener('click', onClick);
    root.addEventListener('keydown', onKeyDown);
    root.addEventListener('focusin', onFocusIn);
    document.addEventListener('keydown', onPageKey);

    const cellOf = id => id && root.querySelector(`[data-asset="${CSS.escape(id)}"]`);

    // The button that had the focus is gone (Cancel, the month header, Undo): back to the photo that had it, or to the Select button.
    let focusFrame = 0;
    const settleFocus = () => {
        cancelAnimationFrame(focusFrame);
        focusFrame = requestAnimationFrame(() => {
            if (!document.activeElement || document.activeElement === document.body) {
                (cellOf(lastCell) || document.querySelector('[data-select-button]'))?.focus({ preventScroll: true });
            }
        });
    };

    document.addEventListener('pl-focus-lost', settleFocus);

    let place = null; // { id, top }: a photo and where it was on the screen

    return {
        // Photos can be selected (the server can change many at once), or not.
        offerSelection(on) {
            offered = on;
        },

        // The selection changed: { on, added, removed } (ids).
        applySelection(change) {
            const wasOn = painter.on;
            painter.apply(change);
            document.querySelector('[data-select-button]')?.setAttribute('aria-pressed', String(change.on));
            if (wasOn && !change.on) {
                settleFocus();
            }
        },

        // Many photos will leave the grid (or come back): notes the first photo on the screen that stays, and where it is. When none on the
        // screen stays, the nearest one after it, or before it, takes the place at the top.
        holdPlace(leaving) {
            const gone = new Set(leaving);
            let above = null;
            place = null;
            for (const cell of root.querySelectorAll('[data-asset]')) {
                if (gone.has(cell.getAttribute('data-asset'))) {
                    continue;
                }
                const box = cell.getBoundingClientRect();
                if (box.bottom <= 0) {
                    above = cell;
                    continue;
                }
                place = { id: cell.getAttribute('data-asset'), top: box.top < window.innerHeight ? box.top : 0 };
                return;
            }
            place = above && { id: above.getAttribute('data-asset'), top: 0 };
        },

        // The grid is drawn again: the noted photo goes back to its place on the screen.
        backToPlace() {
            const cell = place && cellOf(place.id);
            if (cell && !cellOf(lastCell)) {
                lastCell = place.id; // the photo that had the focus is deleted: the keyboard goes on from here
            }
            if (cell) {
                window.scrollBy({ top: cell.getBoundingClientRect().top - place.top, behavior: 'instant' });
            }
            place = null;
            settleFocus();
        },

        // One step back in the browser history. The viewer added "#viewer" to the address when it opened, so this removes
        // it again, and .NET closes the viewer when it hears that the address changed.
        goBack() {
            history.back();
        },

        // After the viewer closed: puts the keyboard focus on the cell of the photo that was shown last. If that cell is
        // not completely on the screen, the page scrolls just enough to show it (in the middle). If it is on the screen,
        // nothing moves.
        reveal(id) {
            const cell = root.querySelector(`[data-asset="${CSS.escape(id)}"]`);
            if (!cell) {
                return;
            }
            const rect = cell.getBoundingClientRect();
            const onScreen = rect.top >= 0 && rect.bottom <= window.innerHeight;
            if (!onScreen) {
                cell.scrollIntoView({ block: 'center', behavior: 'instant' });
            }
            cell.focus({ preventScroll: true });
        },

        dispose() {
            drag?.dispose();
            root.removeEventListener('click', onClick);
            root.removeEventListener('keydown', onKeyDown);
            root.removeEventListener('focusin', onFocusIn);
            document.removeEventListener('keydown', onPageKey);
            document.removeEventListener('pl-focus-lost', settleFocus);
            cancelAnimationFrame(focusFrame);
            intersection.disconnect();
            mutations.disconnect();
            resize.disconnect();
            cancelAnimationFrame(scanFrame);
            cancelAnimationFrame(widthFrame);
            tracked.clear();
        },
    };
}

// The home server was off and is back (the phone app's status watch says so): pictures that failed to load while it was off
// are asked for again. A browser never tries a failed picture again by itself. Only pictures inside `containerSelector`
// that really failed (finished with no pixels) are touched; a picture that has not started loading yet (lazy) is left alone.
export function retryBrokenImages(containerSelector) {
    for (const img of document.querySelectorAll(`${containerSelector} img`)) {
        const src = img.getAttribute('src');
        if (src && img.complete && img.naturalWidth === 0) {
            img.removeAttribute('src');
            img.setAttribute('src', src);
        }
    }
}
