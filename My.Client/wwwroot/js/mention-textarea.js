// Contenteditable textarea with inline "@name" mentions. A chosen mention becomes an atomic
// <span class="mention-chip" contenteditable="false"> so it can't be silently corrupted by
// editing inside it (browsers delete/skip over a contenteditable=false span as one unit) —
// unlike matching "@Name" as plain text, which breaks the moment a character inside it changes.
window.mentionTextArea = {
    attach: function (root, netRef) {
        if (!root) return false;
        if (root.dataset.mentionBound === "1") return true;
        var surface = root.querySelector(".mention-textarea__surface");
        if (!surface) return false;
        root.dataset.mentionBound = "1";

        var counter = root.querySelector(":scope > .mention-textarea__counter");
        if (!counter) {
            counter = document.createElement("span");
            counter.className = "mention-textarea__counter";
            counter.setAttribute("aria-hidden", "true");
            root.appendChild(counter);
        }

        var overlayOpen = false;

        function maxLen() {
            return parseInt(root.getAttribute("data-max-length") || "0", 10) || 0;
        }

        function currentText() {
            return (surface.innerText || "").replace(/ /g, " ").replace(/\r/g, "");
        }

        function currentMentionIds() {
            return Array.prototype.map.call(surface.querySelectorAll(".mention-chip"), function (chip) {
                return chip.dataset.userId;
            });
        }

        function paint(text) {
            var max = maxLen();
            counter.textContent = text.length + "/" + max;
            root.classList.toggle("mention-textarea--empty", !text.length);
            root.classList.toggle("mention-textarea--over", max > 0 && text.length > max);
        }

        // Only a plain text node right before the caret can host an "@query" trigger — the
        // caret is never "inside" an atomic mention chip, so no special-casing is needed there.
        function currentTrigger() {
            var sel = window.getSelection();
            if (!sel.rangeCount) return null;
            var node = sel.anchorNode;
            if (!node || node.nodeType !== Node.TEXT_NODE) return null;
            var textBefore = node.textContent.slice(0, sel.anchorOffset);
            var match = /(?:^|\s)@([^\s@]*)$/.exec(textBefore);
            if (!match) return null;
            return { query: match[1], node: node, start: sel.anchorOffset - match[1].length - 1 };
        }

        function caretOffset() {
            var sel = window.getSelection();
            if (!sel.rangeCount) return { left: 0, top: 0 };
            var range = sel.getRangeAt(0).cloneRange();
            range.collapse(true);
            var rect = range.getClientRects()[0];
            if (!rect) {
                var marker = document.createElement("span");
                marker.textContent = "​";
                range.insertNode(marker);
                rect = marker.getBoundingClientRect();
                var parent = marker.parentNode;
                if (parent) parent.removeChild(marker);
                sel.removeAllRanges();
                sel.addRange(range);
            }
            var hostRect = root.getBoundingClientRect();
            return { left: Math.max(0, rect.left - hostRect.left), top: rect.bottom - hostRect.top };
        }

        function emit() {
            var text = currentText();
            paint(text);

            var trig = currentTrigger();
            if (trig) {
                overlayOpen = true;
                var pos = caretOffset();
                netRef.invokeMethodAsync("OnMentionQuery", trig.query, pos.left, pos.top);
            } else if (overlayOpen) {
                overlayOpen = false;
                netRef.invokeMethodAsync("OnMentionClosed");
            }
            netRef.invokeMethodAsync("NotifyContent", text, currentMentionIds());
        }

        surface.addEventListener("input", emit);
        surface.addEventListener("paste", function (e) {
            e.preventDefault();
            var text = (e.clipboardData || window.clipboardData).getData("text/plain") || "";
            document.execCommand("insertText", false, text);
        });
        surface.addEventListener("keydown", function (e) {
            if (!overlayOpen) return;
            if (e.key === "ArrowDown" || e.key === "ArrowUp" || e.key === "Enter" || e.key === "Tab" || e.key === "Escape") {
                e.preventDefault();
                netRef.invokeMethodAsync("OnMentionKey", e.key);
            }
        });
        surface.addEventListener("blur", function () {
            if (!overlayOpen) return;
            overlayOpen = false;
            netRef.invokeMethodAsync("OnMentionClosed");
        });

        root._mentionTextArea = {
            setText: function (value) {
                var next = value || "";
                if (currentText() === next) { paint(next); return; }
                if (document.activeElement === surface) return;
                surface.textContent = next;
                paint(next);
            },
            layout: function () { paint(currentText()); },
            insertMention: function (userId, name) {
                var trig = currentTrigger();
                if (!trig) return;
                var sel = window.getSelection();
                var range = document.createRange();
                range.setStart(trig.node, Math.max(0, trig.start));
                range.setEnd(trig.node, sel.anchorOffset);
                range.deleteContents();

                var chip = document.createElement("span");
                chip.className = "mention-chip";
                chip.contentEditable = "false";
                chip.dataset.userId = userId;
                chip.dataset.name = name;
                chip.textContent = "@" + name;

                var space = document.createTextNode(" ");
                range.insertNode(space);
                range.insertNode(chip);

                var after = document.createRange();
                after.setStartAfter(space);
                after.collapse(true);
                sel.removeAllRanges();
                sel.addRange(after);

                overlayOpen = false;
                surface.focus();
                emit();
            },
            clear: function () {
                surface.textContent = "";
                paint("");
            },
            focus: function () { surface.focus(); }
        };

        paint(currentText());
        return true;
    },

    setText: function (root, value) {
        if (root && root._mentionTextArea) root._mentionTextArea.setText(value);
    },
    layout: function (root) {
        if (root && root._mentionTextArea) root._mentionTextArea.layout();
    },
    insertMention: function (root, userId, name) {
        if (root && root._mentionTextArea) root._mentionTextArea.insertMention(userId, name);
    },
    clear: function (root) {
        if (root && root._mentionTextArea) root._mentionTextArea.clear();
    },
    focus: function (root) {
        if (root && root._mentionTextArea) root._mentionTextArea.focus();
    }
};
