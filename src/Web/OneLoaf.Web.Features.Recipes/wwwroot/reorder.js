// Reordering of the rows of a list by dragging the handle of a row (.rline__grip) with a finger, a pen or a mouse.
// The row under the pointer is marked while dragging; on release the page gets the old and the new position.
const lists = new WeakMap();

export function attach(list, dotNet, method) {
    detach(list);
    const rows = () => [...list.children].filter(child => child.tagName === 'LI');

    const onDown = event => {
        const grip = event.target.closest('.rline__grip');
        const row = grip?.closest('li');
        if (!row || row.parentElement !== list || (event.pointerType === 'mouse' && event.button !== 0)) {
            return;
        }

        event.preventDefault();
        try {
            grip.setPointerCapture(event.pointerId);
        } catch {
            // Without capture the moves still reach the handle while the pointer stays on it.
        }

        row.classList.add('is-dragging');
        let target = row;

        const mark = next => {
            if (next !== target) {
                target.classList.remove('is-drop-before', 'is-drop-after');
                target = next;
                if (target !== row) {
                    target.classList.add(rows().indexOf(target) < rows().indexOf(row) ? 'is-drop-before' : 'is-drop-after');
                }
            }
        };

        const onMove = move => {
            const over = document.elementFromPoint(move.clientX, move.clientY)?.closest('li');
            mark(over && over.parentElement === list ? over : target);
            const edge = 72;
            if (move.clientY < edge) {
                window.scrollBy(0, -12);
            } else if (move.clientY > window.innerHeight - edge) {
                window.scrollBy(0, 12);
            }
        };

        const finish = commit => {
            grip.removeEventListener('pointermove', onMove);
            grip.removeEventListener('pointerup', onUp);
            grip.removeEventListener('pointercancel', onCancel);
            const from = rows().indexOf(row);
            const to = rows().indexOf(target);
            row.classList.remove('is-dragging');
            target.classList.remove('is-drop-before', 'is-drop-after');
            if (commit && from !== to && from >= 0 && to >= 0) {
                dotNet.invokeMethodAsync(method, from, to);
            }
        };

        const onUp = () => finish(true);
        const onCancel = () => finish(false);
        grip.addEventListener('pointermove', onMove);
        grip.addEventListener('pointerup', onUp);
        grip.addEventListener('pointercancel', onCancel);
    };

    list.addEventListener('pointerdown', onDown);
    lists.set(list, onDown);
}

export function detach(list) {
    const handler = lists.get(list);
    if (handler) {
        list.removeEventListener('pointerdown', handler);
        lists.delete(list);
    }
}
