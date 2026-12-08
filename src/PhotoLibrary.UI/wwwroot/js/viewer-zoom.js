// The rules of the photo viewer's finger and mouse gestures, as plain functions with no page code (no document, no events), so
// that a test can run them in a JavaScript engine. viewer.js uses them.
//  - Task 3.3f-1: what is a tap, what is a double tap.
//  - Task 3.3f-2: the zoom maths. A zoom is { s, x, y }: the zoom layer is drawn with  translate(x px, y px) scale(s)  and its
//    origin in its top-left corner, so a point p of the layer lands on (s * p.x + x, s * p.y + y) of the picture area. All places are
//    in CSS pixels, measured from the top-left corner of the picture area (the stage). A stage is { width, height }, a box is the size
//    the picture really has on the stage at 1x ({ width, height }, see fitBox).

export const TAP_MAX_MOVE_PX = 10;  // a finger that moved this far or more is a swipe or a pan, not a tap (the same as a swipe's first move)
export const TAP_MAX_MS = 500;      // held this long or longer is a long press, not a tap
export const DOUBLE_TAP_MS = 300;   // the second tap must start within this time after the first one ended (Android's own double-tap time)
export const DOUBLE_TAP_PX = 48;    // ...and within this distance of the first one

export const MIN_ZOOM = 1;              // the picture fits the screen
export const MAX_ZOOM = 4;              // the most the person can zoom in (decided with the owner)
export const DOUBLE_TAP_MIN_ZOOM = 2;   // a double tap zooms in at least this much
export const PINCH_LOWEST = 0.7;        // while the fingers are down a pinch may go a little past the two ends: it springs back when they lift
export const PINCH_HIGHEST = 5;
export const WHEEL_STEP_LIMIT = 1.5;    // one wheel event changes the zoom by at most this factor (one notch of a mouse wheel is about this)

// A touch or a click is a tap when it moved less than TAP_MAX_MOVE_PX and was held less than TAP_MAX_MS.
export function isTap(movedPx, heldMs) {
    return movedPx < TAP_MAX_MOVE_PX && heldMs < TAP_MAX_MS;
}

// first = where and when the first tap ended { x, y, t }, second = where and when the next one went down { x, y, t } (t in ms).
export function isDoubleTap(first, second) {
    const gap = second.t - first.t;
    return gap >= 0 && gap <= DOUBLE_TAP_MS && Math.hypot(second.x - first.x, second.y - first.y) <= DOUBLE_TAP_PX;
}

export function clamp(value, low, high) {
    return Math.min(high, Math.max(low, value));
}

// The size a picture (imageWidth x imageHeight, only its shape counts) has on the stage at 1x: as big as fits, nothing cut off
// ("object-fit: contain"). The picture lies in the middle of the stage.
export function fitBox(stage, imageWidth, imageHeight) {
    const ratio = Math.min(stage.width / imageWidth, stage.height / imageHeight);
    return { width: imageWidth * ratio, height: imageHeight * ratio };
}

// The nearest zoom that does not show black beyond the picture's edges. A picture bigger than the stage (in one direction) can
// move until its edge meets the stage's edge; a picture that is smaller than the stage stays in the middle. (At 1x that is x = y = 0.)
export function clampPan(zoom, stage, box) {
    return { s: zoom.s, x: clampAxis(zoom.s, zoom.x, stage.width, box.width), y: clampAxis(zoom.s, zoom.y, stage.height, box.height) };
}

function clampAxis(scale, offset, stageSize, boxSize) {
    const shown = boxSize * scale;
    if (shown <= stageSize) {
        return (stageSize / 2) * (1 - scale); // the middle of the stage stays the middle of the picture
    }
    const mostForward = -scale * (stageSize - boxSize) / 2;       // the picture's left (top) edge meets the stage's
    const mostBackward = stageSize - scale * (stageSize + boxSize) / 2; // its right (bottom) edge meets the stage's
    return clamp(offset, mostBackward, mostForward);
}

// A new scale, with the point (cx, cy) of the stage staying where it is under the finger / mouse. (Not kept inside the picture:
// clampPan does that.)
export function zoomAround(zoom, scale, cx, cy) {
    const factor = scale / zoom.s;
    return { s: scale, x: cx - (cx - zoom.x) * factor, y: cy - (cy - zoom.y) * factor };
}

// A pinch. start = the zoom and the two fingers when the second finger went down: { zoom, centerX, centerY, distance }.
// now = the fingers now: { centerX, centerY, distance }. The point of the picture that was between the fingers stays between
// the fingers, wherever they go and however far apart they are. The scale may go a little past both ends (PINCH_LOWEST to PINCH_HIGHEST).
export function pinch(start, now) {
    const scale = clamp(start.zoom.s * (now.distance / start.distance), PINCH_LOWEST, PINCH_HIGHEST);
    const pointX = (start.centerX - start.zoom.x) / start.zoom.s;
    const pointY = (start.centerY - start.zoom.y) / start.zoom.s;
    return { s: scale, x: now.centerX - pointX * scale, y: now.centerY - pointY * scale };
}

// When the fingers lift: the scale goes back inside MIN_ZOOM to MAX_ZOOM (around the middle between the fingers), and the picture
// goes back inside its edges.
export function settle(zoom, stage, box, centerX, centerY) {
    const scale = clamp(zoom.s, MIN_ZOOM, MAX_ZOOM);
    return clampPan(zoomAround(zoom, scale, centerX, centerY), stage, box);
}

// How much a double tap zooms in: the picture fills the screen (no black bar left in either direction), but at least
// DOUBLE_TAP_MIN_ZOOM, and never more than MAX_ZOOM.
export function doubleTapScale(stage, box) {
    const fill = Math.max(stage.width / box.width, stage.height / box.height);
    return clamp(Math.max(fill, DOUBLE_TAP_MIN_ZOOM), DOUBLE_TAP_MIN_ZOOM, MAX_ZOOM);
}

// The zoom after a double tap at (x, y): zoomed in -> back to normal size; normal size -> in, around the tapped point.
export function doubleTapZoom(zoom, stage, box, x, y) {
    if (zoom.s > MIN_ZOOM + 0.001) {
        return { s: 1, x: 0, y: 0 };
    }
    return clampPan(zoomAround(zoom, doubleTapScale(stage, box), x, y), stage, box);
}

// Ctrl + wheel (a laptop's two-finger pinch sends this too): how much one wheel event zooms. deltaY < 0 (wheel up / fingers apart)
// zooms in. deltaMode 1 = lines (some mice), otherwise pixels.
export function wheelFactor(deltaY, deltaMode) {
    const pixels = deltaMode === 1 ? deltaY * 16 : deltaY;
    return clamp(Math.exp(-pixels * 0.0125), 1 / WHEEL_STEP_LIMIT, WHEEL_STEP_LIMIT);
}

// The sharper picture (the original) is needed when the zoom would stretch the preview past its own pixels: the preview is
// shown (box.width * scale * devicePixelRatio) device pixels wide, and has naturalWidth of them.
export function sharpNeeded(scale, boxWidth, devicePixelRatio, naturalWidth) {
    return scale * boxWidth * devicePixelRatio > naturalWidth;
}
