export function afterStarted(blazor) {
    blazor.registerCustomEventType("artpalettemove", {
        createEventArgs: event => event.detail
    });

    let drag;
    let suppressClick;

    function moveArt(source, destination, artId = source.dataset.paletteArt) {
        const origin = source.closest("[data-art-slot]");
        if (destination && origin !== destination && source.dataset.paletteArt === artId) {
            destination.dispatchEvent(new CustomEvent("artpalettemove", {
                bubbles: true,
                detail: {
                    from: Number(origin.dataset.artSlot),
                    to: Number(destination.dataset.artSlot),
                    artId
                }
            }));
        }
    }

    function clearDrag() {
        if (!drag) return;
        const { source, pointerId, preview, target } = drag;
        drag = undefined;
        source.classList.remove("palette-drag-source");
        target?.classList.remove("palette-drop-target");
        preview?.remove();
        if (source.hasPointerCapture(pointerId)) source.releasePointerCapture(pointerId);
    }

    function dropTarget(event) {
        const cell = document.elementFromPoint(event.clientX, event.clientY)?.closest("[data-art-slot]");
        return cell?.parentElement === drag.palette ? cell : null;
    }

    document.addEventListener("pointerdown", event => {
        if (!event.isPrimary || event.button !== 0) return;
        clearDrag();
        suppressClick = undefined;
        const source = event.target.closest("[data-palette-art]");
        if (!source) return;
        drag = {
            source,
            artId: source.dataset.paletteArt,
            palette: source.closest("[data-ground-palette]"),
            pointerId: event.pointerId,
            x: event.clientX,
            y: event.clientY
        };
    });

    document.addEventListener("pointermove", event => {
        if (drag?.pointerId !== event.pointerId) return;
        if (!drag.source.isConnected) {
            clearDrag();
            return;
        }
        if (!drag.preview) {
            if (Math.hypot(event.clientX - drag.x, event.clientY - drag.y) < 6) return;
            drag.source.setPointerCapture(event.pointerId);
            drag.source.classList.add("palette-drag-source");
            drag.preview = drag.source.querySelector(".art-symbol").cloneNode(true);
            drag.preview.classList.add("palette-drag-preview");
            document.body.append(drag.preview);
        }
        drag.preview.style.left = event.clientX + "px";
        drag.preview.style.top = event.clientY + "px";
        const target = dropTarget(event);
        if (target !== drag.target) {
            drag.target?.classList.remove("palette-drop-target");
            target?.classList.add("palette-drop-target");
            drag.target = target;
        }
    });

    document.addEventListener("pointerup", event => {
        if (drag?.pointerId !== event.pointerId) return;
        const { source, artId, palette, preview } = drag;
        const target = preview ? dropTarget(event) : null;
        clearDrag();
        if (!preview) return;
        suppressClick = palette;
        moveArt(source, target, artId);
    });

    for (const type of ["pointercancel", "lostpointercapture"]) {
        document.addEventListener(type, event => {
            if (drag?.pointerId === event.pointerId && (type === "pointercancel" || event.target === drag.source)) clearDrag();
        });
    }
    window.addEventListener("blur", clearDrag);

    document.addEventListener("click", event => {
        if (event.detail && event.target.closest("[data-ground-palette]") === suppressClick) {
            suppressClick = undefined;
            event.preventDefault();
            event.stopPropagation();
        }
    }, true);

    document.addEventListener("keydown", event => {
        if (event.key === "Escape" && drag?.preview) {
            suppressClick = drag.palette;
            clearDrag();
            event.preventDefault();
            return;
        }
        if (!event.shiftKey || event.altKey || event.ctrlKey || event.metaKey ||
            !["ArrowLeft", "ArrowRight"].includes(event.key)) return;
        const source = event.target.closest("[data-palette-art]");
        if (!source) return;
        const cell = source.closest("[data-art-slot]");
        const direction = event.key === "ArrowLeft" ? -1 : 1;
        const destination = cell.parentElement.querySelector(`[data-art-slot="${Number(cell.dataset.artSlot) + direction}"]`);
        event.preventDefault();
        moveArt(source, destination);
    });
}
