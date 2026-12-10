const buildStorageKey = "xcx-build-v1";
const activeBuildKey = "xcx-build-active-v1";
const buildStoragePrefix = buildStorageKey + ":";
const storageKeyForBuild = id => id === "default" ? buildStorageKey : buildStoragePrefix + id;

window.xcx = {
    loadBuildLibrary() {
        const builds = Object.create(null);
        const starter = localStorage.getItem(buildStorageKey);
        if (starter !== null) builds.default = starter;
        for (const key of Object.keys(localStorage)) {
            if (key.startsWith(buildStoragePrefix)) {
                const saved = localStorage.getItem(key);
                if (saved !== null) builds[key.slice(buildStoragePrefix.length)] = saved;
            }
        }
        return { activeId: localStorage.getItem(activeBuildKey), builds };
    },
    saveBuild(id, json) {
        localStorage.setItem(storageKeyForBuild(id), json);
    },
    deleteBuild(id) {
        localStorage.removeItem(storageKeyForBuild(id));
    },
    restoreBuilds(ids, documents) {
        const keys = ids.map(storageKeyForBuild);
        let saved = 0;
        try {
            for (; saved < keys.length; saved++) {
                localStorage.setItem(keys[saved], documents[saved]);
            }
        } catch (error) {
            for (let index = 0; index < saved; index++) {
                localStorage.removeItem(keys[index]);
            }
            throw error;
        }
    },
    selectBuild(id) {
        localStorage.setItem(activeBuildKey, id);
    },
    focusArtSlot(palette, index) {
        palette.querySelector(`[data-art-slot="${index}"] [data-menu-item]`)?.focus({ preventScroll: true });
    },
    openDialog(dialog) {
        dialog.showModal();
        (dialog.querySelector("[autofocus]") ?? dialog.querySelector("input"))?.focus();
    },
    closeDialog(dialog) {
        dialog.close();
    },
    focusBuildDialog(dialog, id) {
        const target = document.getElementById(id);
        if (target && dialog.contains(target)) target.focus();
    },
    async copyBuildCode(field) {
        if (navigator.clipboard) {
            try {
                await navigator.clipboard.writeText(field.value);
                return true;
            } catch {
                // The browser can deny clipboard access, including on HTTP.
            }
        }
        field.focus();
        field.select();
        return document.execCommand?.("copy") ?? false;
    },
    scrollPicker(dialog, index) {
        const results = dialog.querySelector(".picker-results");
        delete results.dataset.pendingFocus;
        const selected = results.querySelector(`[data-picker-index="${index}"]`);
        results.scrollTop = selected
            ? results.scrollTop + selected.getBoundingClientRect().top - results.getBoundingClientRect().top
            : index * Number(results.dataset.rowHeight);
    },
    downloadBuild(name, json, suffix = ".xcx.json") {
        const file = new Blob([json], { type: "application/json" });
        const url = URL.createObjectURL(file);
        const link = document.createElement("a");
        link.href = url;
        link.download = (name.replace(/[^a-z0-9_-]+/gi, "-") || "cross") + suffix;
        link.click();
        setTimeout(() => URL.revokeObjectURL(url), 1000);
    }
};

function focusPickerResult(list, index) {
    if (index < 0 || index >= Number(list.dataset.pickerCount)) return;

    const selector = `[data-picker-index="${index}"]`;
    const existing = list.querySelector(selector);
    if (existing) {
        delete list.dataset.pendingFocus;
        existing.focus();
        return;
    }

    const height = Number(list.dataset.rowHeight);
    list.dataset.pendingFocus = String(index);
    list.scrollTop = Math.max(0, index * height - (list.clientHeight - height) / 2);
    const stopAt = performance.now() + 1000;
    function focusAfterRender() {
        if (!list.isConnected || list.dataset.pendingFocus !== String(index)) return;
        const result = list.querySelector(selector);
        if (result || performance.now() >= stopAt) {
            delete list.dataset.pendingFocus;
            result?.focus();
        } else {
            requestAnimationFrame(focusAfterRender);
        }
    }
    requestAnimationFrame(focusAfterRender);
}

document.addEventListener("beforetoggle", event => {
    if (event.target.id !== "saved-builds" || event.newState !== "open") return;
    const anchor = document.getElementById("build-switcher").getBoundingClientRect();
    event.target.style.setProperty("--list-left", anchor.left + "px");
    event.target.style.setProperty("--list-top", (anchor.bottom + 4) + "px");
}, true);

document.addEventListener("keydown", event => {
    if (event.altKey || event.ctrlKey || event.metaKey || event.shiftKey) return;

    if (event.key === "ArrowDown" && event.target.id === "build-switcher") {
        event.preventDefault();
        const builds = document.getElementById("saved-builds");
        if (!builds.matches(":popover-open")) event.target.click();
        else builds.querySelector('[aria-current="true"]')?.focus();
        return;
    }

    if (event.key === "ArrowDown" && event.target.matches?.(".picker-search input")) {
        const picker = event.target.closest(".picker");
        const list = picker.querySelector(".picker-results");
        if (Number(list.dataset.pickerCount) > 0) {
            event.preventDefault();
            focusPickerResult(list, Number(list.dataset.inspectedIndex));
        }
        return;
    }

    const item = event.target.closest?.("[data-menu-item]");
    const list = item?.closest("[data-menu-list]");
    if (!list) return;

    if (item.hasAttribute("data-picker-index")) {
        const index = Number(list.dataset.pendingFocus ?? item.dataset.pickerIndex);
        const last = Number(list.dataset.pickerCount) - 1;
        const targets = { ArrowUp: index - 1, ArrowDown: index + 1, Home: 0, End: last };
        if (Object.hasOwn(targets, event.key)) {
            event.preventDefault();
            focusPickerResult(list, targets[event.key]);
            return;
        }
    }

    if (event.key === "Enter" && item.matches(".picker-option.selected")) {
        const confirm = item.closest(".picker").querySelector(".picker-confirm:not(:disabled)");
        if (confirm) {
            event.preventDefault();
            confirm.click();
        }
        return;
    }

    const options = Array.from(list.querySelectorAll("[data-menu-item]:not(:disabled)"));
    const index = options.indexOf(item);
    const skillGroups = list.matches(".skill-groups");
    const grid = list.matches(".art-grid, .palette-slots, .skell-mount-grid");
    let next;
    switch (event.key) {
        case "ArrowUp":
        case "ArrowDown":
            if (skillGroups) {
                const current = item.getBoundingClientRect();
                const down = event.key === "ArrowDown";
                next = options.map(option => {
                    const bounds = option.getBoundingClientRect();
                    const dy = bounds.top + bounds.height / 2 - current.top - current.height / 2;
                    return { option, y: down ? dy : -dy, x: Math.abs(bounds.left - current.left) };
                }).filter(candidate => candidate.y > 20).sort((a, b) =>
                    Math.abs(a.y - b.y) < 5 ? a.x - b.x : a.y - b.y)[0]?.option;
            } else if (grid) {
                const current = item.getBoundingClientRect();
                const down = event.key === "ArrowDown";
                const adjacent = options.filter(option => {
                    const candidate = option.getBoundingClientRect();
                    return Math.abs(candidate.left - current.left) < 2 &&
                        (down ? candidate.top > current.top + 2 : candidate.top < current.top - 2);
                });
                next = down ? adjacent[0] : adjacent.at(-1);
            } else {
                next = options[index + (event.key === "ArrowDown" ? 1 : -1)];
            }
            break;
        case "ArrowLeft":
        case "ArrowRight":
            if (!skillGroups && !grid && !list.matches(".skill-slot-strip")) return;
            next = options[index + (event.key === "ArrowRight" ? 1 : -1)];
            break;
        case "Home":
            next = options[0];
            break;
        case "End":
            next = options.at(-1);
            break;
        default:
            return;
    }
    if (next) {
        event.preventDefault();
        next.focus();
    }
});
