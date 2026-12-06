// Helper of the question dialog (ConfirmDialog.razor). It uses the browser's own <dialog> element with showModal():
// the browser keeps the keyboard focus inside the dialog, the page behind cannot be clicked or swiped, and Esc closes it.
// This file only opens it, puts the focus on the safe button, and tells .NET when the browser closed it
// (Esc, or a click on the dark area around it): that counts as "Cancel".

// Starts. dotNet = the ConfirmDialog component, dialog = the <dialog> element. Returns an object with dispose().
export function show(dialog, dotNet) {
    const onClose = () => dotNet.invokeMethodAsync('OnBrowserClosed');
    // A click on the dark area is a click on the <dialog> itself (the content fills the inside of it).
    const onClick = event => {
        if (event.target === dialog) {
            dialog.close();
        }
    };
    dialog.addEventListener('close', onClose);
    dialog.addEventListener('click', onClick);

    dialog.showModal();
    // The safe button gets the focus, so Enter or Space cannot delete something by accident.
    dialog.querySelector('[data-cancel]')?.focus({ preventScroll: true });

    return {
        dispose() {
            dialog.removeEventListener('close', onClose);
            dialog.removeEventListener('click', onClick);
            // Closing by hand gives the focus back to the button that opened the question.
            if (dialog.open) {
                dialog.close();
            }
        },
    };
}
