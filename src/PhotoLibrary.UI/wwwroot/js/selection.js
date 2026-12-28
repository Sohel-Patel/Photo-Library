// Selecting many photos (task 5.1): what a click or a key means, and the marks on the photos. All rules about WHICH photos are selected are in
// SelectionState.cs; this file only paints what it is told. Blazor draws no photo again for a mark: a month can have hundreds of them.
// The checkbox is not an element: CSS draws it on the cell. A click in its corner counts as a click on it.

// The corner of a cell that is the checkbox: 44 x 44 px at the top left.
export const CHECKBOX = 44;

// x, y = the place of the click inside the cell. Only a mouse sees the checkbox before selection mode starts (it appears under it), so only
// a mouse can click it: a finger there opens the photo, as always.
export function isCheckbox(x, y, mouse) {
    return mouse && x >= 0 && y >= 0 && x < CHECKBOX && y < CHECKBOX;
}

// What a click on a photo does: 'open', 'select' (adds it or takes it out) or 'range' (from the last clicked photo to this one).
export function clickAction({ offered, on, checkbox, shift }) {
    if (!offered) {
        return 'open';
    }
    return shift ? 'range' : on || checkbox ? 'select' : 'open';
}

// What Enter and Space do on a focused photo. null = nothing (a key that is held down must not switch the photo on and off).
export function keyAction({ offered, on, key, shift, repeat }) {
    if (!offered || (key === 'Enter' && !on)) {
        return 'open';
    }
    return repeat ? null : key === ' ' && shift ? 'range' : 'select';
}

// The marks: one class on a cell, and for screen readers it is a checkbox while selection mode is on (outside it a button, as MonthSection.razor writes
// it). Not a button with aria-pressed: Android's WebView then drops the name of the photo, and TalkBack could not say which one it is.
// It keeps its own copy of the selected ids, so a cell that appears later (a month that
// loads again) gets its mark.
export function createPainter(root) {
    const ids = new Set();
    let on = false;

    const paint = cell => {
        const selected = on && ids.has(cell.getAttribute('data-asset'));
        if (cell.classList.contains('selected') !== selected) {
            cell.classList.toggle('selected', selected);
        }
        const checked = on ? String(selected) : null;
        if (cell.getAttribute('aria-checked') !== checked) {
            if (checked === null) {
                cell.setAttribute('role', 'button');
                cell.removeAttribute('aria-checked');
            } else {
                cell.setAttribute('role', 'checkbox');
                cell.setAttribute('aria-checked', checked);
            }
        }
    };
    const paintAll = () => root.querySelectorAll('[data-asset]').forEach(paint);

    return {
        get on() {
            return on;
        },

        // change = { on, added, removed }: only what changed.
        apply(change) {
            change.added.forEach(id => ids.add(id));
            change.removed.forEach(id => ids.delete(id));
            const changed = change.added.length + change.removed.length;
            const switched = on !== change.on;
            on = change.on;
            if (switched) {
                root.toggleAttribute('data-selecting', on);
            }
            if (switched || changed > 20) {
                paintAll(); // one walk over the cells is faster than searching for each
            } else {
                for (const id of [...change.added, ...change.removed]) {
                    const cell = root.querySelector(`[data-asset="${id}"]`);
                    if (cell) {
                        paint(cell);
                    }
                }
            }
        },

        // Cells came or changed their photo. Outside selection mode there is nothing to do: normal scrolling costs nothing.
        paintAgain() {
            if (on) {
                paintAll();
            }
        },
    };
}

// The message with Undo: moves the keyboard focus to its button, and tells .NET while the mouse or the keyboard is on it (its time stands still).
// Focus counts only when it is the visible kind (keyboard): after a click on Delete the focus is on Undo too, and the message must still go away.
export function watchMessage(element, dotNet) {
    let held = false;
    let over = false;
    const look = () => {
        const now = over || !!element.querySelector(':focus-visible');
        if (now !== held) {
            held = now;
            dotNet.invokeMethodAsync('OnHold', held);
        }
    };
    const onEnter = event => {
        over = event.pointerType === 'mouse';
        look();
    };
    const onLeave = () => {
        over = false;
        look();
    };
    const onFocus = () => setTimeout(look); // after the focus has really moved
    element.addEventListener('pointerenter', onEnter);
    element.addEventListener('pointerleave', onLeave);
    element.addEventListener('focusin', onFocus);
    element.addEventListener('focusout', onFocus);

    return {
        // A new text is there. focus: move the focus to its button.
        shown(focus) {
            if (focus) {
                element.querySelector('button')?.focus({ preventScroll: true });
            } else {
                document.dispatchEvent(new Event('pl-focus-lost')); // Undo is gone: timeline.js finds a new place if nothing has the focus
            }
            look();
        },
        dispose() {
            element.removeEventListener('pointerenter', onEnter);
            element.removeEventListener('pointerleave', onLeave);
            element.removeEventListener('focusin', onFocus);
            element.removeEventListener('focusout', onFocus);
            document.dispatchEvent(new Event('pl-focus-lost'));
        },
    };
}
