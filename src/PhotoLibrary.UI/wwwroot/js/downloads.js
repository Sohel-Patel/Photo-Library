// The messages about downloads lie over the page. The page and the other messages at the bottom make room for them with --download-room.
export function watchRoom(list) {
    const root = document.documentElement;
    const observer = new ResizeObserver(() => {
        const height = Math.ceil(list.getBoundingClientRect().height);
        root.style.setProperty('--download-room', height === 0 ? '0px' : `${height + 8}px`);
    });
    observer.observe(list);
    return {
        dispose() {
            observer.disconnect();
            root.style.removeProperty('--download-room');
        }
    };
}
