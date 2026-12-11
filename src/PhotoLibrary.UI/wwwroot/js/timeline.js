// Helper of the photo grid (TimelineGrid.razor). It does these things for .NET and nothing else:
//  0. tells which cell was clicked (or opened with Enter / Space), and after the viewer closed, shows that cell again;
//  1. tells which month blocks ([data-month]) and "rest of the month" blocks ([data-rest]) are near the screen
//     (on it, or within one screen above or below it), so .NET loads photos only for those;
//  2. tells how wide the grid is, so .NET can work out the columns and the height of each month.
// The grid's elements come and go as .NET draws them again; a MutationObserver notices that by itself.

// Starts watching. dotNet = the TimelineGrid component, root = the grid element. Returns an object with dispose().
export function start(dotNet, root) {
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

    // Many changes in one frame (a page of 200 photos) make one scan.
    const mutations = new MutationObserver(() => {
        if (!scanFrame) {
            scanFrame = requestAnimationFrame(scan);
        }
    });
    mutations.observe(root, { childList: true, subtree: true });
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

    // ---- Opening a photo ----
    // ONE listener for the whole grid instead of one per cell (a page can have 2,000 cells).
    // A cell is found by its data-asset (the id of the photo).
    const onClick = event => {
        const cell = event.target.closest('[data-asset]');
        if (cell && root.contains(cell)) {
            dotNet.invokeMethodAsync('OnOpen', cell.getAttribute('data-asset'));
        }
    };
    // Enter or Space on a focused cell opens it too (the cell is a button for the keyboard).
    const onKeyDown = event => {
        if ((event.key === 'Enter' || event.key === ' ') && event.target.hasAttribute?.('data-asset')) {
            event.preventDefault(); // Space would scroll the page
            dotNet.invokeMethodAsync('OnOpen', event.target.getAttribute('data-asset'));
        }
    };
    root.addEventListener('click', onClick);
    root.addEventListener('keydown', onKeyDown);

    return {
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
            root.removeEventListener('click', onClick);
            root.removeEventListener('keydown', onKeyDown);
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
