// A lock shared by all tabs of this browser (navigator.locks), used while one tab refreshes the tokens.
// navigator.locks exists only on https and on localhost. On plain http (http://192.168.x.x) this returns
// null and the app works without the lock (it still reads the tokens again before refreshing).

// Waits for the lock and returns an object with release(). The lock is held until release() is called.
export function acquire(name) {
    if (!navigator.locks) {
        return null;
    }

    return new Promise(acquired => {
        navigator.locks.request(name, () => new Promise(release => acquired({ release })));
    });
}
