// The rules of the photo viewer's finger and mouse gestures, as plain functions with no page code (no document, no events), so
// that a test can run them in a JavaScript engine. viewer.js uses them. Task 3.3f-1: what is a tap, what is a double tap.
// (Task 3.3f-2 adds the zoom maths here.)

export const TAP_MAX_MOVE_PX = 10;  // a finger that moved this far or more is a swipe or a pan, not a tap (the same as a swipe's first move)
export const TAP_MAX_MS = 500;      // held this long or longer is a long press, not a tap
export const DOUBLE_TAP_MS = 300;   // the second tap must start within this time after the first one ended (Android's own double-tap time)
export const DOUBLE_TAP_PX = 48;    // ...and within this distance of the first one

// A touch or a click is a tap when it moved less than TAP_MAX_MOVE_PX and was held less than TAP_MAX_MS.
export function isTap(movedPx, heldMs) {
    return movedPx < TAP_MAX_MOVE_PX && heldMs < TAP_MAX_MS;
}

// first = where and when the first tap ended { x, y, t }, second = where and when the next one went down { x, y, t } (t in ms).
export function isDoubleTap(first, second) {
    const gap = second.t - first.t;
    return gap >= 0 && gap <= DOUBLE_TAP_MS && Math.hypot(second.x - first.x, second.y - first.y) <= DOUBLE_TAP_PX;
}
