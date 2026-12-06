// Helper of the photo grid (TimelineGrid.razor). It does two things for .NET and does nothing else:
//  1. tells which month blocks ([data-month]) and "rest of the month" blocks ([data-rest]) are near the screen
//     (on it, or within one screen above or below it), so .NET loads photos only for those;
//  2. tells how wide the grid is, so .NET can work out the columns and the height of each month.
// The grid's elements come and go as .NET draws them again; a MutationObserver notices that by itself.

// Starts watching. dotNet = the TimelineGrid component, root = the grid element. Returns an object with dispose().
export function start(dotNet, root) {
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

    return {
        dispose() {
            intersection.disconnect();
            mutations.disconnect();
            resize.disconnect();
            cancelAnimationFrame(scanFrame);
            cancelAnimationFrame(widthFrame);
            tracked.clear();
        },
    };
}
