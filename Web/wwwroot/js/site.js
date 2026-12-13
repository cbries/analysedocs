$(function () {
    "use strict";

    if (!document.getElementById("confirmationDialog") || !document.getElementById("previewWrap")
        || !document.getElementById("gpuMonitor") || !document.getElementById("analysisLogDialog")) {
        $("#notice").text("Die WebApp wurde aktualisiert. Bitte starte sie neu und lade die Seite erneut.")
            .addClass("error").removeClass("hidden");
        return;
    }

    let snapshot = null;
    let selected = -1;
    let currentPlan = null;
    let selectedKey = null;
    let filter = "all";
    let saving = false;
    let applyingRequest = false;
    let estimateStart = null;
    let estimateBaseline = 0;
    let requestInFlight = false;
    const token = $('input[name="__RequestVerificationToken"]').val();
    const galleryOnlyMedia = window.matchMedia("(max-width: 760px), (max-height: 760px) and (pointer: coarse)");
    const galleryOnlyRequested = new URLSearchParams(window.location.search).get("ansicht") === "galerie";
    let galleryOnly = galleryOnlyRequested || galleryOnlyMedia.matches;
    document.body.classList.toggle("gallery-only", galleryOnly);

    function activateStep(step, updateUrl) {
        const target = galleryOnly ? "galerie"
            : ["analyse", "plan", "finalisieren", "fotos", "galerie"].includes(step) ? step : "analyse";
        if (target === "finalisieren" && snapshot) render(snapshot, false);
        const previous = $(".nav-link.active").attr("href")?.slice(1);
        $(".step-tab").each(function () {
            const active = $(this).attr("aria-controls") === target;
            $(this).toggleClass("active", active).attr("aria-selected", String(active)).attr("tabindex", active ? "0" : "-1");
        });
        $("#analyse, #plan, #finalisieren, #fotos, #galerie").each(function () { $(this).toggleClass("hidden", this.id !== target); });
        $("#documentTabs, .document-action").toggleClass("hidden", target === "fotos" || target === "galerie");
        $("#dockerWorkspaceInfo").toggleClass("hidden", target === "galerie");
        $(".breadcrumb").text(target === "galerie" ? "Mediengalerie" : target === "fotos" ? "Medienarchiv" : "Dokumentenarchiv");
        $("#reviewFooter").toggleClass("hidden", target !== "plan");
        $("#pageFooter").toggleClass("hidden", target === "plan");
        $(".workspace").toggleClass("review-active", target === "plan");
        $(".nav-link").each(function () {
            const active = $(this).attr("href") === "#" + target;
            $(this).toggleClass("active", active);
            if (active) $(this).attr("aria-current", "page");
            else $(this).removeAttr("aria-current");
        });
        if (previous && previous !== target) $(".main-scroll").scrollTop(0);
        if (target === "analyse" && previous !== target) loadPlans();
        if (target === "fotos") setTimeout(refreshPhoto, 0);
        if (target === "galerie") setTimeout(function () {
            if (!galleryData && !galleryBusy && $("#galleryPath").val().toString().trim()) loadGallery(true);
        }, 0);
        if (updateUrl || galleryOnly && window.location.hash !== "#galerie")
            window.history.replaceState(null, "", "#" + target);
    }

    $(".step-tab").on("click", function () { activateStep($(this).attr("aria-controls"), true); });
    $("#openFinalize").on("click", function () { activateStep("finalisieren", true); });
    $("#backToReview").on("click", function () { activateStep("plan", true); });
    $(".step-tab").on("keydown", function (event) {
        if (!["ArrowLeft", "ArrowRight", "Home", "End"].includes(event.key)) return;
        event.preventDefault();
        const tabs = $(".step-tab");
        const index = tabs.index(this);
        const next = event.key === "Home" ? 0 : event.key === "End" ? tabs.length - 1
            : (index + (event.key === "ArrowRight" ? 1 : -1) + tabs.length) % tabs.length;
        tabs.eq(next).trigger("click").trigger("focus");
    });
    $(".nav-link").on("click", function (event) {
        event.preventDefault();
        activateStep($(this).attr("href").slice(1), true);
    });
    $(window).on("hashchange", function () { activateStep(window.location.hash.slice(1), false); });
    activateStep(window.location.hash.slice(1), false);
    galleryOnlyMedia.addEventListener("change", function () {
        const next = galleryOnlyRequested || galleryOnlyMedia.matches;
        if (next === galleryOnly) return;
        galleryOnly = next;
        document.body.classList.toggle("gallery-only", galleryOnly);
        activateStep(galleryOnly ? "galerie" : window.location.hash.slice(1), false);
        if (!galleryOnly) { loadPlans(); poll(); }
    });

    const monitor = document.getElementById("gpuMonitor");
    const monitorFrame = document.getElementById("monitorFrame");
    monitor.addEventListener("toggle", function () {
        if (monitor.open) monitorFrame.src = monitorFrame.dataset.src;
        else monitorFrame.removeAttribute("src");
    });
    $("#monitorReload").on("click", function () { monitorFrame.src = monitorFrame.dataset.src; });

    function showNotice(message, isError) {
        $("#notice").text(message).toggleClass("error", !!isError).removeClass("hidden");
    }

    document.getElementById("confirmationDialog").addEventListener("keydown", function (event) {
        if (event.key === "Escape") {
            event.preventDefault();
            this.close("cancel");
        }
    });

    function showDialog(title, message, action, danger, informational) {
        const dialog = document.getElementById("confirmationDialog");
        $("#confirmationTitle").text(title);
        $("#confirmationMessage").text(message);
        $("#confirmationKind").text(informational ? "HINWEIS" : "BESTÄTIGUNG");
        $("#confirmationAccept").text(action).toggleClass("button-primary", !danger).toggleClass("button-danger", !!danger);
        $("#confirmationCancel").toggleClass("hidden", !!informational);
        $("#confirmationIcon").toggleClass("danger", !!danger);
        $("#confirmationIcon i").attr("class", danger ? "fa-solid fa-triangle-exclamation"
            : informational ? "fa-solid fa-circle-info" : "fa-solid fa-circle-question");
        dialog.returnValue = "";
        return new Promise(function (resolve) {
            dialog.addEventListener("close", function () { resolve(dialog.returnValue === "confirm"); }, { once: true });
            dialog.showModal();
            document.getElementById(informational ? "confirmationAccept" : "confirmationCancel").focus();
        });
    }

    async function validateForm(form) {
        const invalid = Array.from(form.elements).find(element => element.willValidate && !element.validity.valid);
        if (!invalid) return true;
        const labelElement = invalid.labels?.[0];
        const label = (labelElement?.querySelector("span") || labelElement)?.innerText.trim() || "Eingabe";
        const validity = invalid.validity;
        let detail = "Bitte überprüfe die Eingabe.";
        if (validity.valueMissing) detail = "Bitte fülle dieses Feld aus.";
        else if (validity.badInput || validity.typeMismatch) detail = "Bitte gib einen gültigen Wert ein.";
        else if (validity.rangeUnderflow) detail = "Der Wert muss mindestens " + invalid.min + " sein.";
        else if (validity.rangeOverflow) detail = "Der Wert darf höchstens " + invalid.max + " sein.";
        else if (validity.stepMismatch) detail = "Bitte gib einen zulässigen Wert ein.";
        await showDialog("Eingabe prüfen", label + "\n\n" + detail, "Verstanden", false, true);
        const details = invalid.closest("details");
        if (details) details.open = true;
        invalid.focus();
        return false;
    }

    function planFingerprint(data) {
        return JSON.stringify([data?.planPath, data?.planHash, data?.state, data?.processed, data?.total,
            data?.failed, data?.skipped, data?.entries]);
    }

    let previewLoading = null;
    let previewDocument = null;
    let previewRenderTask = null;
    let previewGeneration = 0;
    let previewRenderVersion = 0;
    let previewSource = null;
    let previewPlan = null;
    let previewIndex = -1;
    let previewPage = 1;
    let previewAbort = null;

    function clearPreview() {
        previewGeneration++;
        previewRenderVersion++;
        if (previewAbort) previewAbort.abort();
        previewAbort = null;
        if (previewRenderTask) previewRenderTask.cancel();
        previewRenderTask = null;
        if (previewLoading) previewLoading.destroy().catch(error => console.error("PDF-Vorschau konnte nicht freigegeben werden:", error));
        previewLoading = null;
        previewDocument = null;
        previewSource = null;
        previewPlan = null;
        previewIndex = -1;
        $("#previewCanvas").addClass("hidden");
        $("#previewPrevious, #previewNext").prop("disabled", true);
        $("#previewRetry").addClass("hidden");
    }

    function previewError(error) {
        $("#previewCanvas").addClass("hidden");
        $("#previewPrevious, #previewNext").prop("disabled", true);
        $("#previewPage").text("Vorschau nicht verfügbar");
        $("#previewMessage").removeClass("hidden").addClass("error")
            .text("Vorschau konnte nicht geladen werden: " + error.message);
        $("#previewRetry").removeClass("hidden");
    }

    async function previewWithTimeout(promise) {
        let timer;
        try {
            return await Promise.race([
                promise,
                new Promise((_, reject) => {
                    timer = setTimeout(() => reject(new Error("Zeitüberschreitung. Bitte versuche es erneut.")), 30000);
                })
            ]);
        } finally {
            clearTimeout(timer);
        }
    }

    async function renderPreviewPage() {
        const document = previewDocument;
        if (!document) return;
        const generation = previewGeneration;
        const version = ++previewRenderVersion;
        if (previewRenderTask) previewRenderTask.cancel();
        previewRenderTask = null;
        try {
            const page = await previewWithTimeout(document.getPage(previewPage));
            if (generation !== previewGeneration || version !== previewRenderVersion) return;
            const width = $("#previewWrap").innerWidth();
            if (!width) return;
            const original = page.getViewport({ scale: 1 });
            const viewport = page.getViewport({ scale: width / original.width });
            const ratio = Math.min(window.devicePixelRatio || 1, 2);
            const canvas = window.document.createElement("canvas");
            canvas.id = "previewCanvas";
            canvas.setAttribute("aria-label", "PDF-Seitenvorschau");
            canvas.width = Math.ceil(viewport.width * ratio);
            canvas.height = Math.ceil(viewport.height * ratio);
            canvas.style.width = viewport.width + "px";
            previewRenderTask = page.render({ canvas: canvas, viewport: viewport, transform: [ratio, 0, 0, ratio, 0, 0] });
            await previewWithTimeout(previewRenderTask.promise);
            if (generation !== previewGeneration || version !== previewRenderVersion) return;
            previewRenderTask = null;
            $("#previewCanvas").replaceWith(canvas);
            $("#previewMessage").addClass("hidden").removeClass("error");
            $("#previewRetry").addClass("hidden");
            $("#previewPage").text("Seite " + previewPage + " von " + document.numPages);
            $("#previewPrevious").prop("disabled", previewPage <= 1);
            $("#previewNext").prop("disabled", previewPage >= document.numPages);
        } catch (error) {
            if (generation === previewGeneration && version === previewRenderVersion) {
                if (previewRenderTask) previewRenderTask.cancel();
                previewRenderTask = null;
                previewError(error);
            }
        }
    }

    async function showPreview(entry, index) {
        clearPreview();
        previewSource = entry.source;
        previewPlan = snapshot.planPath;
        previewIndex = index;
        const generation = previewGeneration;
        const url = "/?handler=Document&index=" + index;
        $("#previewOpen").attr("href", url);
        $("#previewPage").text("PDF wird geladen …");
        $("#previewMessage").removeClass("hidden error").text("PDF wird geladen …");
        try {
            const pdfjs = await previewWithTimeout(import("/lib/pdfjs/build/pdf.mjs"));
            if (generation !== previewGeneration) return;
            pdfjs.GlobalWorkerOptions.workerSrc = "/lib/pdfjs/build/pdf.worker.mjs";
            const options = {
                cMapUrl: "/lib/pdfjs/cmaps/", cMapPacked: true,
                standardFontDataUrl: "/lib/pdfjs/standard_fonts/",
                wasmUrl: "/lib/pdfjs/wasm/", iccUrl: "/lib/pdfjs/iccs/"
            };
            if (/\.pdf$/i.test(entry.fileName)) options.url = url;
            else {
                previewAbort = new AbortController();
                const response = await previewWithTimeout(fetch(url, { signal: previewAbort.signal }));
                if (!response.ok) {
                    const details = response.headers.get("content-type")?.includes("application/json") ? await response.json() : null;
                    throw new Error(details?.error || "Serverfehler " + response.status);
                }
                options.data = new Uint8Array(await previewWithTimeout(response.arrayBuffer()));
                if (generation !== previewGeneration) return;
            }
            previewLoading = pdfjs.getDocument(options);
            const document = await previewWithTimeout(previewLoading.promise);
            if (generation !== previewGeneration) return;
            previewDocument = document;
            previewPage = 1;
            await renderPreviewPage();
        } catch (error) {
            if (generation === previewGeneration) {
                if (previewAbort) previewAbort.abort();
                previewAbort = null;
                if (previewLoading) previewLoading.destroy().catch(error => console.error("PDF-Vorschau konnte nicht freigegeben werden:", error));
                previewLoading = null;
                previewError(error);
            }
        }
    }

    $("#previewPrevious").on("click", function () {
        if (previewDocument && previewPage > 1) { previewPage--; renderPreviewPage(); }
    });
    $("#previewNext").on("click", function () {
        if (previewDocument && previewPage < previewDocument.numPages) { previewPage++; renderPreviewPage(); }
    });
    $("#previewRetry").on("click", function () {
        if (snapshot?.entries[selected]) showPreview(snapshot.entries[selected], selected);
    });
    let previewResize;
    new ResizeObserver(function () {
        clearTimeout(previewResize);
        previewResize = setTimeout(renderPreviewPage, 150);
    }).observe(document.getElementById("previewWrap"));

    function errorText(xhr) {
        return xhr.responseJSON?.error || "Die Anfrage ist fehlgeschlagen. Bitte prüfe, ob die WebApp läuft.";
    }

    function post(handler, data) {
        return $.ajax({
            url: "/?handler=" + handler,
            method: "POST",
            contentType: "application/json",
            headers: { RequestVerificationToken: token },
            data: data === undefined ? "{}" : JSON.stringify(data)
        });
    }

    function get(handler, data) {
        return $.getJSON("/?handler=" + handler, data);
    }

    function busy(state) {
        return state === "running" || state === "cancelling" || state === "applying";
    }

    function futureDate(entry) {
        const now = new Date();
        const today = now.getFullYear() + "-" + String(now.getMonth() + 1).padStart(2, "0")
            + "-" + String(now.getDate()).padStart(2, "0");
        return typeof entry.date === "string" && /^\d{4}-\d{2}-\d{2}$/.test(entry.date) && entry.date > today;
    }

    function attention(entry) {
        return !entry.date || !!entry.dateSource || futureDate(entry) || entry.analyzedPages < entry.pages
            || (entry.taxSuggested === true && entry.taxConfirmed == null);
    }

    function taxRelated(entry) {
        return entry.taxConfirmed === true || (entry.taxSuggested === true && entry.taxConfirmed !== false);
    }

    function visibleEntries() {
        if (!snapshot) return [];
        const query = $("#search").val().toString().toLocaleLowerCase();
        return snapshot.entries.map((entry, index) => ({ entry, index })).filter(function ({ entry }) {
            const searchable = (entry.fileName + " " + entry.category + " " + entry.source).toLocaleLowerCase();
            return !(filter === "open" && entry.reviewed) && !(filter === "done" && !entry.reviewed)
                && !(filter === "attention" && !attention(entry)) && !(filter === "tax" && !taxRelated(entry))
                && searchable.includes(query);
        });
    }

    function adjacentDocument(direction) {
        const indexes = visibleEntries().map(item => item.index);
        return direction < 0 ? indexes.filter(index => index < selected).at(-1)
            : indexes.find(index => index > selected);
    }

    function updateDocumentNavigation() {
        $("#previousDocument").prop("disabled", saving || selected < 0 || adjacentDocument(-1) === undefined);
        $("#nextDocument").prop("disabled", saving || selected < 0 || adjacentDocument(1) === undefined);
    }

    function labelFor(state) {
        return ({
            idle: ["Bereit", "neutral"], running: ["Analysiert", "running"],
            cancelling: ["Abbruch läuft", "warning"], completed: ["Abgeschlossen", "good"],
            cancelled: ["Abgebrochen", "warning"], loaded: ["Geladen", "neutral"],
            applying: ["Wird ausgeführt", "running"], applied: ["Ausgeführt", "good"],
            error: ["Fehler", "warning"], "apply-error": ["Ausführung prüfen", "warning"],
            "apply-partial": ["Mit Hinweisen beendet", "warning"]
        })[state] || [state, "neutral"];
    }

    function renderAnalysisLog(data) {
        const signature = JSON.stringify([data.planPath, data.total, data.entries, data.skippedDocuments, data.analysisFiles, data.analysisFailures, data.limitExcludedFiles]);
        const items = $("#analysisLogItems");
        if (items.data("signature") === signature) return;
        items.data("signature", signature).empty();
        const failures = data.analysisFailures || [];
        const skipped = data.skippedDocuments || [];
        const excluded = data.limitExcludedFiles || [];
        const failedSources = new Set(failures.map(item => item.source));
        const skippedSources = new Set(skipped.map(item => item.source));
        const accounted = new Set([...data.entries.map(entry => entry.source), ...failedSources, ...skippedSources]);
        const pending = (data.analysisFiles || []).filter(source => !accounted.has(source));
        $("#analysisLogSummary").text((data.total + excluded.length) + " erfasst · " + data.entries.length + " Vorschläge im Plan · "
            + skipped.length + " übersprungen · " + failures.length + " fehlgeschlagen"
            + (data.analysisFiles ? " · " + pending.length + " offen · " + excluded.length + " durch Limit ausgelassen" : ""));
        $("#analysisLogNote").text(!data.planPath ? "Starte eine Analyse oder lade einen Plan."
            : data.analysisFiles
            ? "Übersprungene Dateien stehen nur im angegebenen ursprünglichen Plan. Offene Dateien wurden noch nicht abgeschlossen."
            : "Älterer Plan: Nur gespeicherte Ergebnisse sind bekannt; frühere Fehler und offene Dateien wurden möglicherweise nicht protokolliert.");
        function row(status, title, source, detail) {
            const element = $("<div>", { class: "apply-log-item " + status }).append($("<strong>").text(title));
            element.append($("<code>").text(source));
            if (detail) element.append($("<p>").text(detail));
            items.append(element);
        }
        failures.forEach(item => row("failed", "Fehlgeschlagen", item.source, item.message
            + (data.entries.some(entry => entry.source === item.source) ? " Ein älterer Vorschlag bleibt im Plan." : "")));
        skipped.forEach(item => row("skipped", "Bereits analysiert – nicht in diesem Plan", item.source, "Ursprünglicher Plan: " + item.planPath));
        excluded.forEach(source => row("skipped", "Durch Dokumentenlimit ausgelassen", source, ""));
        pending.forEach(source => row("skipped", "Noch offen", source, ""));
        data.entries.forEach(entry => {
            if (!failedSources.has(entry.source) && !skippedSources.has(entry.source))
                row("success", "Vorschlag im aktuellen Plan", entry.source, entry.category + "/" + entry.fileName);
        });
        if (!items.children().length) items.append($("<p>").text("Noch keine Analyseergebnisse vorhanden."));
    }

    $(".open-analysis-log").on("click", function () {
        if (snapshot) renderAnalysisLog(snapshot);
        document.getElementById("analysisLogDialog").showModal();
    });
    $("#closeAnalysisLog").on("click", function () { document.getElementById("analysisLogDialog").close(); });

    function render(data, forceDetail) {
        const refreshPlans = currentPlan !== data.planPath || (snapshot && busy(snapshot.state) && !busy(data.state));
        if (estimateStart && data.state === "running" && snapshot && data.skipped > snapshot.skipped) {
            estimateStart = Date.now();
            estimateBaseline = data.processed;
        }
        if (currentPlan !== data.planPath) {
            currentPlan = data.planPath;
            selected = -1;
            selectedKey = null;
            if (data.planPath) $("#outputPath, #finalOutputPath").val(data.output || "");
        }
        snapshot = data;
        $("#loadedPlanPath").text(data.planPath || "Kein Plan geladen");
        if (refreshPlans) loadPlans();
        if (document.getElementById("categoriesDialog").open
            && categoryListSignature !== JSON.stringify(data.categories)) renderCategories();
        const running = busy(data.state);
        const editable = !running && !saving && data.state !== "applied" && !!data.planPath;
        const status = labelFor(data.state);
        $("#stateBadge").text(status[0]).attr("class", "status-badge " + status[1]);
        $("#processedCount").text(data.processed);
        $("#totalCount").text(data.total);
        const percentage = data.total ? Math.min(100, Math.round(data.processed / data.total * 100)) : 0;
        $("#percentage").text(percentage + " %");
        $("#progressBar").val(percentage);
        $("#progressMessage").text(data.message || "Starte eine Analyse, um den Fortschritt zu sehen.");
        $("#skippedDetails").toggleClass("hidden", !data.skipped);
        $("#skippedCount").text(data.skipped || 0);
        $("#planSkipped").toggleClass("hidden", !data.skipped).text(data.skipped
            + " bereits analysierte Dateien sind nicht Teil dieses Plans. Ihre ursprünglichen Pläne stehen im Analyseprotokoll.");
        const skippedList = $("#skippedList").empty();
        (data.skippedDocuments || []).forEach(function (item) {
            skippedList.append($("<p>").text(item.source + " — ursprünglicher Plan: " + item.planPath));
        });
        if (document.getElementById("analysisLogDialog").open) renderAnalysisLog(data);
        $("#currentFile").toggleClass("hidden", !data.activeFileName).attr("title", data.current || data.lastAttempted || "");
        $("#currentFileLabel").text(data.current ? "Aktuelle Eingabedatei" : "Zuletzt versucht");
        $("#currentFileName").text(data.activeFileName || "");
        $("#cancelBtn").toggleClass("hidden", data.state !== "running" && data.state !== "cancelling")
            .prop("disabled", data.state === "cancelling");
        $("#resumeBtn").toggleClass("hidden", !data.planPath || running || data.state === "applied");
        $("#startBtn, #countBtn, #openRulesDialog, .open-categories, #resumeBtn, #loadForm input, #loadForm button, #recentPlans button").prop("disabled", running || saving);
        $("#applyBtn").prop("disabled", applyingRequest || !editable || data.entries.length === 0);
        $("#fillDatesBtn").prop("disabled", !editable || !data.entries.some(entry =>
            !entry.date && entry.fileName.toLocaleLowerCase().startsWith("ohne-datum-")));
        $("#applyMode").prop("disabled", !editable);
        $("#finalOutputPath, #finalisieren .browse-folder").prop("disabled", !editable);
        $("#outputPath, [data-target='outputPath']").prop("disabled", data.state === "applying");
        $("#finalPlanPath").text(data.planPath || "Kein Plan geladen");
        $("#finalDocumentCount").text(data.entries.length);
        const reviewedCount = data.entries.filter(entry => entry.reviewed).length;
        $("#finalReviewCount").text(reviewedCount + " geprüft · " + (data.entries.length - reviewedCount) + " offen");
        $("#finalTaxCount").text(data.entries.filter(entry => entry.taxConfirmed === true).length);
        const warnings = [];
        if (data.entries.length > reviewedCount) warnings.push((data.entries.length - reviewedCount) + " Dokumente sind noch nicht als geprüft markiert.");
        if (data.processed < data.total || data.failed > 0) warnings.push("Der Analyseplan ist unvollständig oder enthält Fehler.");
        if (data.skipped) warnings.push(data.skipped + " bereits analysierte Dateien sind nicht Teil dieses Plans.");
        if (data.entries.some(futureDate)) warnings.push("Einige Dokumente haben ein Datum in der Zukunft.");
        const pendingTax = data.entries.filter(entry => entry.taxSuggested === true && entry.taxConfirmed == null).length;
        if (pendingTax) warnings.push(pendingTax + " Steuerhinweise sind noch ungeprüft.");
        if ($("#editStatus").data("dirty")) warnings.push("Die Änderung am ausgewählten Dokument ist noch nicht gespeichert.");
        $("#finalWarnings").toggleClass("hidden", warnings.length === 0).text(warnings.join(" "));
        const applyStatus = ["applying", "applied", "apply-partial", "apply-error"].includes(data.state)
            ? labelFor(data.state) : ["Bereit", "neutral"];
        $("#applyStateBadge").text(applyStatus[0]).attr("class", "status-badge " + applyStatus[1]);
        const applyTotal = data.applyTotal || 0;
        const applyProcessed = data.applyProcessed || 0;
        const applyPercentage = applyTotal ? Math.min(100, Math.round(applyProcessed / applyTotal * 100)) : 0;
        $("#applyProcessed").text(applyProcessed);
        $("#applyTotal").text(applyTotal);
        $("#applyPercentage").text(applyPercentage + " %");
        $("#applyProgress").val(applyPercentage);
        $("#applyMessage").text(["applying", "applied", "apply-partial", "apply-error"].includes(data.state) ? data.message : "Noch nicht gestartet.");
        $("#applyCurrent").toggleClass("hidden", !data.applyCurrent).text(data.applyCurrent || "");
        const applyLog = data.applyLog || [];
        $("#applyLog").toggleClass("hidden", applyLog.length === 0);
        const countStatus = status => applyLog.filter(entry => entry.status === status).length;
        $("#applyLogSummary").text(countStatus("success") + " archiviert · " + countStatus("skipped")
            + " übersprungen · " + countStatus("failed") + " fehlgeschlagen");
        const logSignature = JSON.stringify(applyLog);
        const logItems = $("#applyLogItems");
        if (logItems.data("signature") !== logSignature) {
            logItems.empty().data("signature", logSignature);
            applyLog.forEach(function (entry) {
                const title = entry.status === "success" ? entry.message : entry.status === "skipped" ? "Übersprungen" : "Fehlgeschlagen";
                const row = $("<div>", { class: "apply-log-item " + entry.status }).append($("<strong>").text(title));
                if (entry.source) row.append($("<code>").text("Quelle: " + entry.source));
                if (entry.destination) row.append($("<code>").text("Ziel: " + entry.destination));
                if (entry.status !== "success") row.append($("<p>").text(entry.message));
                logItems.append(row);
            });
        }
        $("#planLocation").toggleClass("hidden", !data.planPath);
        $("#planLocationText").text(data.planPath || "");
        $("#documentCount").text(data.entries.length + (data.entries.length === 1 ? " Vorschlag" : " Vorschläge"));
        $("#filterAll").text(data.entries.length);
        $("#filterOpen").text(data.entries.filter(entry => !entry.reviewed).length);
        $("#filterDone").text(data.entries.filter(entry => entry.reviewed).length);
        $("#filterAttention").text(data.entries.filter(attention).length);
        $("#filterTax").text(data.entries.filter(taxRelated).length);
        if (estimateStart && data.state === "running" && data.processed > estimateBaseline && data.processed < data.total) {
            const remaining = Math.ceil((Date.now() - estimateStart) / (data.processed - estimateBaseline) * (data.total - data.processed) / 60000);
            $("#eta").text("ca. " + Math.max(1, remaining) + " Min. verbleibend");
        } else {
            $("#eta").text("");
        }
        if (!running) estimateStart = null;

        const errors = $("#errors").empty().toggleClass("hidden", data.errors.length === 0);
        data.errors.forEach(function (error) { errors.append($("<p>").text(error)); });
        if (data.state === "error") showNotice(data.message, true);

        if (selected >= data.entries.length) selected = -1;
        renderList();
        if (selected >= 0) renderDetail(forceDetail);
        else {
            $("#detailContent").addClass("hidden");
            $("#emptyDetail").removeClass("hidden");
            $("#saveBtn").prop("disabled", true);
            $("#editStatus").text("").data("dirty", false);
            if (previewSource !== null) clearPreview();
        }
    }

    function renderList() {
        if (!snapshot) return;
        const list = $("#documentList").empty();
        const visible = visibleEntries();
        visible.forEach(function ({ entry, index }) {
            const button = $("<button>", { type: "button", class: "document-item" })
                .prop("disabled", saving)
                .toggleClass("selected", index === selected)
                .data("source", entry.source)
                .attr("aria-label", entry.fileName + " – " + (entry.reviewed ? "Fertig" : "Offen")
                    + (attention(entry) ? " – Hinweis" : ""))
                .on("click", function () { selectDocument(index); });
            button.append($("<span>", { class: "file-icon" }).append($("<i>", { class: /\.pdf$/i.test(entry.fileName) ? "fa-regular fa-file-pdf" : "fa-regular fa-file-word", "aria-hidden": "true" })));
            const content = $("<span>", { class: "document-item-content" });
            content.append($("<span>", { class: "document-name" }).text(entry.fileName));
            const dateLabel = entry.dateSource === "filename" ? " · Ersatzdatum aus Dateiname"
                : entry.dateSource === "file-created" ? " · Ersatzdatum aus Dateierstellung"
                : entry.dateSource === "file-modified" ? " · Ersatzdatum aus Dateiänderung" : "";
            content.append($("<span>", { class: "document-meta" }).text((entry.date || "Kein Datum erkannt") + dateLabel));
            const tags = $("<span>").css("display", "block").append($("<span>", { class: "document-tag" }).text(entry.category));
            tags.append($("<span>", { class: "document-tag " + (entry.reviewed ? "done" : "open") })
                .text(entry.reviewed ? "Fertig" : "Offen"));
            if (attention(entry)) tags.append($("<span>", { class: "document-tag attention" }).text("Hinweis"));
            if (taxRelated(entry)) tags.append($("<span>", { class: "document-tag" })
                .text(entry.taxConfirmed === true ? "Steuer bestätigt" : "Steuer prüfen"));
            content.append(tags);
            button.append(content);
            list.append(button);
        });
        list.toggleClass("hidden", visible.length === 0);
        $("#emptyList").toggleClass("hidden", visible.length !== 0);
        $("#emptyList strong").text(snapshot.entries.length ? "Keine Treffer" : "Noch keine Dokumente");
        $("#emptyList p").text(snapshot.entries.length
            ? "Passe Suche oder Filter an."
            : "Starte eine Analyse oder öffne einen vorhandenen Plan.");
        updateDocumentNavigation();
    }

    async function selectDocument(index) {
        if (saving) return;
        const plan = snapshot?.planPath;
        const planHash = snapshot?.planHash;
        const source = snapshot?.entries[index]?.source;
        const previousSource = snapshot?.entries[selected]?.source;
        if (!source) return;
        if (selected !== index && $("#editStatus").data("dirty")) {
            if (!await showDialog("Änderungen verwerfen?", "Nicht gespeicherte Änderungen gehen verloren.",
                "Änderungen verwerfen", true)) {
                $("#documentList .document-item").filter(function () { return $(this).data("source") === source; }).trigger("focus");
                return;
            }
        }
        if (snapshot?.planPath !== plan || snapshot?.planHash !== planHash || snapshot?.entries[selected]?.source !== previousSource) {
            showNotice("Der Plan hat sich geändert. Bitte wähle das Dokument erneut aus.", true);
            return;
        }
        selected = snapshot.entries.findIndex(entry => entry.source === source);
        if (selected < 0) { showNotice("Das Dokument ist nicht mehr im Plan enthalten.", true); return; }
        selectedKey = null;
        $("#editStatus").data("dirty", false);
        renderList();
        renderDetail(true);
    }

    $("#previousDocument, #nextDocument").on("click", function () {
        const index = adjacentDocument(this.id === "previousDocument" ? -1 : 1);
        if (index !== undefined) selectDocument(index);
    });

    let taxYearEdited = false;

    function taxYearFromFilename() {
        const match = /^(\d{4})\d{4}-/.exec($("#editFileName").val().toString());
        return match ? match[1] : "";
    }

    function updateTaxYearControl(editable) {
        const selected = $('input[name="taxDecision"]:checked').val() === "yes";
        const enabled = editable && selected;
        $("#taxYearField").toggleClass("hidden", !selected);
        $("#taxYear").prop("disabled", !enabled).prop("required", enabled);
    }

    const categoryCollator = new Intl.Collator("de", { sensitivity: "base", numeric: true });
    const categoryGroups = {
        "Arbeit und Vorsorge": ["Arbeit und Gehalt", "Bildung", "Rente", "Vorsorge"],
        "Familie und Gesundheit": ["Familie", "Gesundheit", "Kinder"],
        "Finanzen und Behörden": ["Bank", "Behörden", "Finanzen und Steuern", "Versicherungen"],
        "Mobilität und Freizeit": ["Fahrzeuge", "Mitgliedschaften", "Reisen"],
        "Wohnen und Versorgung": ["Energie und Versorgung", "Telekommunikation", "Wohnen"],
        "Unterlagen": ["Post und Zugangsdaten", "Quittungen", "Rechnungen", "Verträge"]
    };
    let categoryView = "tree";

    function setCategoryView(view) {
        categoryView = view;
        const tree = view === "tree";
        $("#categorySplit").toggleClass("hidden", tree);
        $("#categoryTree").toggleClass("hidden", !tree);
        $("#editForm").toggleClass("tree-mode", tree);
        $("#categoryViewSplit").toggleClass("active", !tree).attr("aria-pressed", String(!tree));
        $("#categoryViewTree").toggleClass("active", tree).attr("aria-pressed", String(tree));
        if (snapshot && selected >= 0) renderDetail(false);
    }

    $("#categoryViewSplit").on("click", function () { setCategoryView("split"); });
    $("#categoryViewTree").on("click", function () { setCategoryView("tree"); });

    function categoryGroup(category) {
        return Object.keys(categoryGroups).find(name =>
            categoryGroups[name].some(item => item.toLocaleLowerCase("de") === category.toLocaleLowerCase("de")))
            || "Weitere Kategorien";
    }

    function renderCategoryOptions(options, activeCategories, selectedGroup, selectedCategory) {
        const groups = new Map();
        options.forEach(function (category) {
            const group = categoryGroup(category);
            if (!groups.has(group)) groups.set(group, []);
            groups.get(group).push(category);
        });
        if (!groups.has(selectedGroup)) groups.set(selectedGroup, []);
        const groupSelect = $("#editCategoryGroup").empty();
        [...groups.keys()].sort(categoryCollator.compare).forEach(function (name) {
            groupSelect.append($("<option>").val(name).text(name));
        });
        groupSelect.val(selectedGroup);
        const select = $("#editCategory").empty();
        select.append($("<option>", { value: "", disabled: true }).text("Kategorie auswählen"));
        groups.get(selectedGroup).sort(categoryCollator.compare).forEach(function (category) {
            select.append($("<option>").val(category).text(category
                + (activeCategories.includes(category) ? "" : " (nicht mehr in der Liste)")));
        });
        select.val(selectedCategory || "");
        select.data("signature", JSON.stringify([options, activeCategories, selectedGroup]));
        const tree = $("#categoryTree").empty();
        [...groups.keys()].sort(categoryCollator.compare).forEach(function (name) {
            const group = $("<div>", { class: "category-tree-group" }).append($("<strong>").text(name));
            groups.get(name).sort(categoryCollator.compare).forEach(function (category) {
                group.append($("<label>", { class: "category-tree-option" })
                    .append($("<input>", { type: "radio", name: "categoryTreeChoice", value: category }))
                    .append($("<span>").text(category
                        + (activeCategories.includes(category) ? "" : " (nicht mehr in der Liste)"))));
            });
            tree.append(group);
        });
    }

    function renderDetail(force) {
        const entry = snapshot.entries[selected];
        if (!entry) return;
        const key = JSON.stringify([entry.source, entry.category, entry.fileName, entry.taxSuggested,
            entry.taxReason, entry.taxConfirmed, entry.taxYear, entry.reviewed]);
        const editable = !saving && !busy(snapshot.state) && snapshot.state !== "applied";
        $("#emptyDetail").addClass("hidden");
        $("#detailContent").removeClass("hidden");
        $("#saveBtn, #editFileName, #remember, #reviewed, #acceptCategorySuggestion, input[name='taxDecision']").prop("disabled", !editable);
        $("#editCategoryGroup, #editCategory").prop("disabled", !editable || categoryView === "tree");
        updateTaxYearControl(editable);
        $("#futureDateHint").toggleClass("hidden", !futureDate(entry));
        const categorySelect = $("#editCategory");
        const dirty = !force && $("#editStatus").data("dirty");
        const value = dirty ? categorySelect.val() : entry.category;
        const group = dirty ? $("#editCategoryGroup").val() : categoryGroup(entry.category);
        const options = snapshot.categories.slice();
        if (!options.includes(entry.category)) options.push(entry.category);
        if (value && !options.includes(value)) options.push(value);
        const signature = JSON.stringify([options, snapshot.categories, group]);
        if (categorySelect.data("signature") !== signature) {
            renderCategoryOptions(options, snapshot.categories, group, value);
        }
        categorySelect.val(value || "");
        $("#categoryTree input").prop("disabled", !editable || categoryView !== "tree")
            .prop("checked", false).filter(function () { return this.value === value; }).prop("checked", true);
        if (!force && key === selectedKey) return;
        if (!force && $("#editStatus").data("dirty")) return;
        selectedKey = key;
        $("#detailTitle").text(entry.fileName);
        $("#documentFormat").text(entry.fileName.split(".").pop().toUpperCase());
        $("#detailSource").text(entry.source);
        $("#detailReason").text(entry.reason || "");
        $("#categorySuggestion").toggleClass("hidden", !entry.categorySuggestion);
        $("#categorySuggestionText").text(entry.categorySuggestion || "");
        const dateHint = entry.dateSource === "filename"
            ? "Ersatzdatum aus dem ursprünglichen Dateinamen; es kann das Scandatum sein."
            : entry.dateSource === "file-created"
                ? "Ersatzdatum aus dem Erstellungsdatum der Datei; es ist nicht unbedingt das Dokumentdatum."
            : entry.dateSource === "file-modified"
                ? "Ersatzdatum aus dem Änderungsdatum der Datei; es ist nicht unbedingt das Dokumentdatum." : "";
        $("#fallbackDateHint").toggleClass("hidden", !dateHint)
            .text(dateHint ? dateHint + " Bitte prüfen." : "");
        $("#editFileName").val(entry.fileName);
        $("#taxSuggestion").text(entry.taxSuggested === true ? "KI-Hinweis: möglicherweise steuerrelevant – bitte prüfen."
            : entry.taxSuggested === false ? "Die KI hat keine mögliche Steuerrelevanz erkannt. Du kannst dennoch eine Kopie auswählen."
            : "Für dieses Dokument liegt keine KI-Steuereinschätzung vor. Du kannst eine Kopie auswählen.");
        $("#taxReason").text(entry.taxReason || "");
        $('input[name="taxDecision"][value="' + (entry.taxConfirmed === true ? "yes" : entry.taxConfirmed === false ? "no" : "pending") + '"]').prop("checked", true);
        taxYearEdited = entry.taxYear != null;
        const documentYear = typeof entry.date === "string" && /^\d{4}-\d{2}-\d{2}$/.test(entry.date)
            ? entry.date.slice(0, 4) : "";
        $("#taxYear").val(entry.taxYear ?? (taxYearFromFilename() || documentYear));
        updateTaxYearControl(editable);
        $("#remember").prop("checked", false);
        $("#reviewed").prop("checked", !!entry.reviewed);
        $("#editStatus").text("").data("dirty", false);
        if (previewSource !== entry.source || previewPlan !== snapshot.planPath || previewIndex !== selected)
            showPreview(entry, selected);
    }

    function poll() {
        if (galleryOnly) return;
        if (requestInFlight) return;
        requestInFlight = true;
        get("Status").done(function (data) { render(data, false); })
            .fail(function (xhr) { showNotice(errorText(xhr), true); })
            .always(function () { requestInFlight = false; });
    }

    let inputPathSequence = 0;

    function addInputPath(value = "") {
        const id = "inputPathExtra" + (++inputPathSequence);
        const input = $("<input>", { id: id, class: "input-path", type: "text", required: true,
            placeholder: "/pfad/zu/dokumenten", autocomplete: "off", "aria-label": "Weiterer Eingabeordner" }).val(value);
        const browse = $("<button>", { type: "button", class: "browse-folder", "data-target": id,
            "aria-label": "Eingabeordner auswählen", title: "Eingabeordner auswählen" })
            .append($("<i>", { class: "fa-solid fa-folder-open", "aria-hidden": "true" }));
        const remove = $("<button>", { type: "button", class: "button button-outline button-small remove-input-path",
            "aria-label": "Eingabeordner entfernen", title: "Eingabeordner entfernen" })
            .append($("<i>", { class: "fa-solid fa-xmark", "aria-hidden": "true" }));
        $("#inputPaths").append($("<div>", { class: "input-path-row" }).append(
            $("<div>", { class: "input-wrap path-input" })
                .append($("<i>", { class: "fa-regular fa-folder-open", "aria-hidden": "true" }), input, browse),
            remove));
        $("#countResult").text("Noch nicht gezählt");
    }

    function inputPaths() {
        return $(".input-path").map(function () { return $(this).val().toString().trim(); }).get();
    }

    $("#addInputPath").on("click", function () { addInputPath(); $("#inputPaths .input-path").last().trigger("focus"); });
    $("#inputPaths").on("click", ".remove-input-path", function () {
        $(this).closest(".input-path-row").remove();
        $("#countResult").text("Noch nicht gezählt");
    });

    $("#countBtn").on("click", function () {
        const inputs = inputPaths();
        const output = $("#outputPath").val().toString().trim();
        if (inputs.some(input => !input) || !output) { showNotice("Bitte Eingabe- und Archivordner angeben.", true); return; }
        $("#countBtn").prop("disabled", true);
        $.getJSON("/?handler=Count&" + $.param({ inputs: inputs, output: output }, true))
            .done(function (result) {
                $("#countResult").text(result.count + (result.count === 1 ? " Dokument gefunden" : " Dokumente gefunden"));
                $("#notice").addClass("hidden");
            }).fail(function (xhr) { showNotice(errorText(xhr), true); })
            .always(function () { $("#countBtn").prop("disabled", busy(snapshot?.state)); });
    });

    $("#inputPaths").on("input", ".input-path", function () { $("#countResult").text("Noch nicht gezählt"); });
    $("#outputPath, #finalOutputPath").on("input", function () {
        const other = this.id === "outputPath" ? "#finalOutputPath" : "#outputPath";
        $(other).val($(this).val());
        $("#countResult").text("Noch nicht gezählt");
    });

    let folderTarget = null;
    let folderCurrent = null;
    let folderParent = null;
    let folderRequest = null;

    function browseFolder(path) {
        if (folderRequest) folderRequest.abort();
        folderCurrent = null;
        folderParent = null;
        $("#selectFolder, #folderParent").prop("disabled", true);
        $("#folderPath").prop("disabled", true);
        $("#folderError").addClass("hidden").text("");
        $("#folderList").empty().append($("<div>", { class: "folder-list-message" }).text("Lade Ordner …"));
        folderRequest = get("Directories", { path: path }).done(function (result) {
            folderCurrent = result.path;
            folderParent = result.parent;
            $("#folderPath").val(result.path);
            $("#selectFolder").prop("disabled", false);
            $("#folderParent").prop("disabled", !folderParent);
            const list = $("#folderList").empty();
            if (!result.directories.length)
                list.append($("<div>", { class: "folder-list-message" }).text("Keine Unterordner vorhanden."));
            result.directories.forEach(function (directory) {
                const button = $("<button>", { type: "button", class: "folder-item" })
                    .append($("<i>", { class: "fa-regular fa-folder", "aria-hidden": "true" }))
                    .append($("<span>").text(directory.name))
                    .on("click", function () { browseFolder(directory.path); });
                list.append(button);
            });
        }).fail(function (xhr, status) {
            if (status === "abort") return;
            $("#folderList").empty();
            $("#folderError").text(errorText(xhr)).removeClass("hidden");
        }).always(function () {
            folderRequest = null;
            $("#folderPath").prop("disabled", false);
        });
    }

    $(document).on("click", ".browse-folder", function () {
        folderTarget = $("#" + $(this).data("target"));
        $("#folderDialogTitle").text(folderTarget.hasClass("photo-input") ? "Medienordner auswählen"
            : folderTarget.hasClass("input-path") ? "Eingabeordner auswählen" : "Zielordner auswählen");
        const path = folderTarget.val().toString().trim();
        $("#folderPath").val(path);
        document.getElementById("folderDialog").showModal();
        browseFolder(path);
    });
    $("#folderPath").on("input", function () {
        $("#selectFolder").prop("disabled", !folderCurrent || $(this).val().toString() !== folderCurrent);
    });
    $("#folderPathForm").on("submit", async function (event) {
        event.preventDefault();
        if (await validateForm(this)) browseFolder($("#folderPath").val().toString().trim());
    });
    $("#folderParent").on("click", function () { if (folderParent) browseFolder(folderParent); });
    $("#folderHome").on("click", function () { browseFolder(""); });
    $("#selectFolder").on("click", function () {
        if (!folderCurrent || $("#folderPath").val().toString() !== folderCurrent) return;
        folderTarget.val(folderCurrent).trigger("input");
        document.getElementById("folderDialog").close();
    });
    $("#closeFolderDialog, #cancelFolderDialog").on("click", function () {
        document.getElementById("folderDialog").close();
    });
    $("#folderDialog").on("close", function () {
        if (folderRequest) folderRequest.abort();
        folderTarget = null;
    });

    let photoSnapshot = null;
    let photoDirty = false;
    let photoBusy = false;
    let photoPoll = null;
    let photoInputCounter = 0;
    let photoVersion = 0;

    function activateMediaStep(step) {
        $(".media-step").each(function () {
            const active = $(this).attr("aria-controls") === step;
            $(this).toggleClass("active", active).attr("aria-selected", String(active)).attr("tabindex", active ? "0" : "-1");
        });
        $("#mediaSetup, #photoResults, #mediaRun").each(function () { $(this).toggleClass("hidden", this.id !== step); });
        $("#photoProgressPanel").toggleClass("hidden", step === "mediaSetup");
    }

    $(".media-step").on("click", function () { activateMediaStep($(this).attr("aria-controls")); });
    $(".media-step").on("keydown", function (event) {
        if (!["ArrowLeft", "ArrowRight", "Home", "End"].includes(event.key)) return;
        event.preventDefault();
        const tabs = $(".media-step");
        const index = tabs.index(this);
        const next = event.key === "Home" ? 0 : event.key === "End" ? tabs.length - 1
            : (index + (event.key === "ArrowRight" ? 1 : -1) + tabs.length) % tabs.length;
        tabs.eq(next).trigger("click").trigger("focus");
    });
    $("#photoNext").on("click", function () { activateMediaStep("mediaRun"); });

    function mediaSize(bytes) {
        const units = ["B", "KiB", "MiB", "GiB", "TiB"];
        let unit = 0;
        while (bytes >= 1024 && unit < units.length - 1) { bytes /= 1024; unit++; }
        return bytes.toLocaleString("de-DE", { maximumFractionDigits: 1 }) + " " + units[unit];
    }

    function mediaInventory(data) {
        return data.photoCount + (data.photoCount === 1 ? " Foto" : " Fotos")
            + " · " + data.videoCount + (data.videoCount === 1 ? " Video" : " Videos")
            + " · " + data.ignoredCount + (data.ignoredCount === 1 ? " andere Datei" : " andere Dateien");
    }

    let galleryData = null;
    let galleryBusy = false;
    let galleryRequest = null;
    let galleryVersion = 0;
    let gallerySelection = -1;
    let galleryViewerVersion = 0;
    let galleryPrepareAbort = null;
    let galleryRejecting = false;
    const galleryViewer = document.getElementById("galleryViewer");
    const gallerySettings = document.getElementById("gallerySettings");
    let gallerySettingsPath = "";

    function galleryUrl(item, variant, download) {
        return "/?" + new URLSearchParams({ handler: "GalleryMedia", indexId: galleryData.indexId,
            id: item.id, variant: variant || "original", download: String(!!download) });
    }

    function galleryFailure(message) {
        $("#galleryError").text(message).removeClass("hidden");
        $("#galleryStatus").text("Die Galerie konnte nicht aktualisiert werden.");
        if (!galleryData) $("#galleryCount").text("Kein Archiv geladen");
    }

    function gallerySetBusy(value) {
        galleryBusy = value;
        $("#galleryForm :input, #galleryFilters :input").prop("disabled", value);
        $("#refreshGallery").prop("disabled", value);
        $("#galleryPrevious").prop("disabled", value || !galleryData || galleryData.page <= 1);
        $("#galleryNext").prop("disabled", value || !galleryData || galleryData.page >= galleryData.pageCount);
        $("#galleryPageForm :input").prop("disabled", value || !galleryData || galleryData.pageCount <= 1);
        $("#galleryGrid").attr("aria-busy", String(value));
    }

    function renderGallery(data) {
        galleryData = data;
        $("#galleryError").addClass("hidden");
        $("#galleryStatus").text(data.photoCount.toLocaleString("de-DE") + (data.photoCount === 1 ? " Foto · " : " Fotos · ")
            + data.videoCount.toLocaleString("de-DE") + (data.videoCount === 1 ? " Video" : " Videos")
            + (data.undatedCount ? " · " + data.undatedCount + " ohne Tagesordnerdatum" : ""));
        const selectedYear = $("#galleryYear").val();
        $("#galleryYear").empty().append($("<option>", { value: "" }).text("Alle Jahre"));
        data.years.forEach(year => $("#galleryYear").append($("<option>", { value: year }).text(year)));
        $("#galleryYear").val(data.years.some(year => String(year) === selectedYear) ? selectedYear : "");
        const filterSummary = [];
        if ($("#galleryYear").val()) filterSummary.push($("#galleryYear").val());
        if ($("#galleryMonth").val()) filterSummary.push($("#galleryMonth option:selected").text());
        if ($("#galleryFrom").val()) filterSummary.push("ab " + $("#galleryFrom").val());
        if ($("#galleryTo").val()) filterSummary.push("bis " + $("#galleryTo").val());
        filterSummary.push($("#galleryKind").val() === "all" ? "Alle Medien" : $("#galleryKind option:selected").text());
        filterSummary.push($("#galleryOrder option:selected").text());
        $("#galleryFilterSummary").text(filterSummary.join(" · "));
        const start = (data.page - 1) * 24;
        $("#galleryCount").text(data.matching ? (start + 1).toLocaleString("de-DE") + "–"
            + (start + data.items.length).toLocaleString("de-DE") + " von " + data.matching.toLocaleString("de-DE") + " Medien" : "Keine Treffer");
        $("#galleryPageInput").val(data.page).attr("max", data.pageCount);
        $("#galleryPageTotal").text(data.pageCount.toLocaleString("de-DE"));
        $("#galleryPageForm").removeClass("hidden");
        $("#galleryEmpty").toggleClass("hidden", data.items.length > 0);
        $("#galleryEmpty h3").text(data.total ? "Keine Medien für diesen Zeitraum" : "Das Archiv ist noch leer");
        $("#galleryEmpty p").text(data.total ? "Ändere die Filter oder setze sie zurück."
            : "In diesem Ordner wurden keine unterstützten Fotos oder Videos gefunden.");
        const grid = $("#galleryGrid").empty();
        data.items.forEach((item, position) => {
            const thumbnail = $("<div>", { class: "gallery-thumb" }).append(
                $("<i>", { class: "fa-solid " + (item.isVideo ? "fa-film" : "fa-image") + " gallery-placeholder", "aria-hidden": "true" }));
            const image = $("<img>", { loading: "lazy", decoding: "async", alt: "" });
            image.on("load", function () { thumbnail.find(".gallery-placeholder").addClass("hidden"); })
                .on("error", function () {
                    $(this).addClass("hidden");
                    thumbnail.append($("<span>", { class: "gallery-thumbnail-error" }).text("Vorschau nicht verfügbar"));
                }).attr("src", galleryUrl(item, "thumbnail"));
            thumbnail.append(image);
            if (item.isVideo) thumbnail.append($("<span>", { class: "gallery-video-badge" })
                .append($("<i>", { class: "fa-solid fa-play", "aria-hidden": "true" }), " Video"));
            const card = $("<button>", { type: "button", class: "gallery-card", "aria-label": (item.isVideo ? "Video öffnen: " : "Foto öffnen: ") + item.name })
                .append(thumbnail, $("<span>", { class: "gallery-card-info" }).append(
                    $("<strong>", { title: item.name }).text(item.name),
                    $("<small>").text((item.date || "Ohne Tagesordnerdatum") + " · " + mediaSize(item.length))));
            card.on("click", function () { if (!galleryBusy) openGalleryItem(position); });
            grid.append(card);
        });
    }

    async function requestGallery(handler, data, isPost) {
        const version = ++galleryVersion;
        if (galleryRequest) galleryRequest.abort();
        gallerySetBusy(true);
        $("#galleryError").addClass("hidden");
        $("#galleryStatus").text(isPost ? "Archivverzeichnis wird eingelesen. Bei Netzwerkordnern kann das etwas dauern …" : "Medien werden geladen …");
        galleryRequest = isPost ? post(handler, data) : get(handler, data);
        try {
            const result = await galleryRequest;
            if (version !== galleryVersion) return false;
            renderGallery(result);
            return true;
        } catch (xhr) {
            if (version === galleryVersion && xhr.statusText !== "abort") galleryFailure(errorText(xhr));
            return false;
        } finally {
            if (version === galleryVersion) { galleryRequest = null; gallerySetBusy(false); }
        }
    }

    function loadGallery(reuse, preserveFilters) {
        if (preserveFilters !== true) document.getElementById("galleryFilters").reset();
        return requestGallery("GalleryLoad", { path: $("#galleryPath").val().toString().trim(), reuse: reuse === true }, true)
            .then(loaded => loaded && preserveFilters === true ? loadGalleryPage(1) : loaded);
    }

    function loadGalleryPage(page) {
        if (!galleryData) { galleryFailure("Bitte zuerst das Medienarchiv laden."); return Promise.resolve(false); }
        return requestGallery("Gallery", { indexId: galleryData.indexId, pageNumber: page,
            year: $("#galleryYear").val(), month: $("#galleryMonth").val(), from: $("#galleryFrom").val(),
            to: $("#galleryTo").val(), kind: $("#galleryKind").val(), order: $("#galleryOrder").val() }, false);
    }

    $("#openGallerySettings").on("click", function () {
        gallerySettingsPath = $("#galleryPath").val();
        gallerySettings.showModal();
    });
    $("#refreshGallery").on("click", function () { loadGallery(false, true); });
    $("#closeGallerySettings, #cancelGallerySettings").on("click", function () { gallerySettings.close(); });
    $("#gallerySettings").on("close", function () { $("#galleryPath").val(gallerySettingsPath); });
    $("#galleryForm").on("submit", async function (event) {
        event.preventDefault();
        if (!await validateForm(this)) return;
        if ($("#galleryPath").val() !== gallerySettingsPath) {
            galleryData = null;
            $("#galleryGrid").empty();
            $("#galleryCount").text("Das neue Archiv wird geladen.");
            $("#galleryPageForm").addClass("hidden");
        }
        gallerySettingsPath = $("#galleryPath").val();
        gallerySettings.close();
        loadGallery();
    });
    $("#galleryFilters").on("submit", async function (event) {
        event.preventDefault();
        if (await validateForm(this)) loadGalleryPage(1);
    }).on("change", function () { loadGalleryPage(1); });
    $("#galleryReset").on("click", function () { document.getElementById("galleryFilters").reset(); loadGalleryPage(1); });
    $("#galleryPageForm").on("submit", async function (event) {
        event.preventDefault();
        if (!await validateForm(this)) return;
        if (!await loadGalleryPage(document.getElementById("galleryPageInput").valueAsNumber) && galleryData)
            $("#galleryPageInput").val(galleryData.page);
    });
    $("#galleryPrevious").on("click", function () { loadGalleryPage(galleryData.page - 1); });
    $("#galleryNext").on("click", function () { loadGalleryPage(galleryData.page + 1); });

    function clearGalleryMedia() {
        galleryViewerVersion++;
        if (galleryPrepareAbort) galleryPrepareAbort.abort();
        galleryPrepareAbort = null;
        $("#galleryStage video").each(function () {
            $(this).off();
            this.pause();
            this.removeAttribute("src");
            this.load();
        });
        $("#galleryStage img").off();
        $("#galleryStage").empty();
    }

    function mountGalleryMedia(item, variant, version) {
        const medium = item.isVideo ? $("<video>", { controls: true, playsinline: true, preload: "metadata" })
            : $("<img>", { alt: item.name });
        medium.on(item.isVideo ? "loadeddata" : "load", function () {
            if (version === galleryViewerVersion && !$("#galleryViewerMessage").hasClass("error"))
                $("#galleryViewerMessage").text("");
        }).on("error", function () {
            if (version !== galleryViewerVersion) return;
            $("#galleryViewerMessage").text("Der Browser kann dieses Medium nicht anzeigen. "
                + "Versuche eine kompatible Version oder lade das Original herunter.").addClass("error");
            $("#galleryCompatible").removeClass("hidden");
        }).attr("src", galleryUrl(item, variant));
        $("#galleryStage").empty().append(medium);
    }

    async function prepareGalleryMedia() {
        if (galleryRejecting || !galleryData || gallerySelection < 0) return;
        const item = galleryData.items[gallerySelection];
        clearGalleryMedia();
        const version = galleryViewerVersion;
        const indexId = galleryData.indexId;
        const variant = item.isVideo ? "video" : "image";
        galleryPrepareAbort = new AbortController();
        $("#galleryCompatible").prop("disabled", true);
        $("#galleryViewerMessage").text(item.isVideo ? "Kompatibles Video wird lokal vorbereitet. "
            + "Das kann bei großen Videos länger dauern. Schließen bricht die Vorbereitung ab." : "Bildvorschau wird lokal vorbereitet …").removeClass("error");
        try {
            const response = await fetch("/?handler=GalleryPrepare", { method: "POST",
                headers: { "Content-Type": "application/json", RequestVerificationToken: token },
                body: JSON.stringify({ indexId, id: item.id, variant }), signal: galleryPrepareAbort.signal });
            if (!response.headers.get("content-type")?.includes("application/json"))
                throw new Error("Die Medienvorbereitung ist fehlgeschlagen (HTTP " + response.status + ").");
            const result = await response.json();
            if (!response.ok) throw new Error(result.error || "Die Medienvorbereitung ist fehlgeschlagen.");
            if (version !== galleryViewerVersion) return;
            $("#galleryCompatible").addClass("hidden");
            $("#galleryViewerMessage").text("Vorschau wird geladen …");
            mountGalleryMedia(item, variant, version);
        } catch (error) {
            if (error.name !== "AbortError" && version === galleryViewerVersion)
                $("#galleryViewerMessage").text(error.message).addClass("error");
        } finally {
            if (version === galleryViewerVersion) {
                galleryPrepareAbort = null;
                $("#galleryCompatible").prop("disabled", false);
            }
        }
    }

    function openGalleryItem(position) {
        clearGalleryMedia();
        gallerySelection = position;
        const item = galleryData.items[position];
        $("#galleryViewerTitle").text(item.name);
        $("#galleryViewerInfo").text((item.date || "Ohne Tagesordnerdatum") + " · " + mediaSize(item.length) + " · " + item.relativePath);
        const absolute = (galleryData.page - 1) * 24 + position + 1;
        $("#galleryViewerPosition").text(absolute + " / " + galleryData.matching);
        $("#galleryViewerPrevious").prop("disabled", absolute <= 1);
        $("#galleryViewerNext").prop("disabled", absolute >= galleryData.matching);
        $("#galleryDownload").attr("href", galleryUrl(item, "original", true));
        $("#galleryCompatible").toggleClass("hidden", !item.isVideo).prop("disabled", false);
        $("#galleryReject").toggleClass("hidden", item.isVideo).prop("disabled", galleryRejecting);
        $("#galleryViewerMessage").text("Medium wird geladen …").removeClass("error");
        if (!galleryViewer.open) galleryViewer.showModal();
        if (!item.isVideo && !item.browserImage) prepareGalleryMedia();
        else mountGalleryMedia(item, "original", galleryViewerVersion);
    }

    async function moveGalleryViewer(delta) {
        if (galleryBusy || !galleryData || gallerySelection < 0) return;
        const next = gallerySelection + delta;
        if (next >= 0 && next < galleryData.items.length) { openGalleryItem(next); return; }
        const page = galleryData.page + delta;
        if (page < 1 || page > galleryData.pageCount) return;
        if (await loadGalleryPage(page) && galleryViewer.open) openGalleryItem(delta > 0 ? 0 : galleryData.items.length - 1);
    }

    async function rejectGalleryPhoto() {
        if (galleryBusy || galleryRejecting || !galleryData || gallerySelection < 0) return;
        const item = galleryData.items[gallerySelection];
        if (item.isVideo) return;
        const position = gallerySelection;
        const previousPage = galleryData.page;
        const request = { indexId: galleryData.indexId, id: item.id, pageNumber: previousPage,
            year: $("#galleryYear").val() ? Number($("#galleryYear").val()) : null,
            month: $("#galleryMonth").val() ? Number($("#galleryMonth").val()) : null,
            from: $("#galleryFrom").val(), to: $("#galleryTo").val(),
            kind: $("#galleryKind").val(), order: $("#galleryOrder").val() };
        galleryRejecting = true;
        clearGalleryMedia();
        gallerySetBusy(true);
        $("#galleryReject, #galleryViewerPrevious, #galleryViewerNext, #galleryCompatible").prop("disabled", true);
        $("#galleryViewerMessage").text("Foto wird im Medienarchiv nach 0000-00-00 verschoben …").removeClass("error");
        try {
            const result = await post("GalleryReject", request);
            renderGallery(result.gallery);
            galleryRejecting = false;
            if (galleryViewer.open) {
                if (result.gallery.items.length) {
                    const next = result.gallery.page < previousPage ? result.gallery.items.length - 1
                        : Math.min(position, result.gallery.items.length - 1);
                    openGalleryItem(next);
                } else galleryViewer.close();
            }
            $("#galleryStatus").append(document.createTextNode(" · Foto aussortiert nach: " + result.destination));
            if (result.warning) {
                $("#galleryError").text(result.warning).removeClass("hidden");
                if (galleryViewer.open) $("#galleryViewerMessage").text(result.warning).addClass("error");
            }
        } catch (xhr) {
            const message = "Aussortieren konnte nicht bestätigt werden: " + errorText(xhr) + " Bitte die Galerie aktualisieren.";
            $("#galleryViewerMessage").text(message).addClass("error");
            $("#galleryError").text(message).removeClass("hidden");
        } finally {
            galleryRejecting = false;
            gallerySetBusy(false);
            $("#galleryReject").prop("disabled", false);
            if (!galleryPrepareAbort) $("#galleryCompatible").prop("disabled", false);
            if (galleryData && gallerySelection >= 0) {
                const absolute = (galleryData.page - 1) * 24 + gallerySelection + 1;
                $("#galleryViewerPrevious").prop("disabled", absolute <= 1);
                $("#galleryViewerNext").prop("disabled", absolute >= galleryData.matching);
            }
        }
    }

    $("#galleryClose").on("click", function () { galleryViewer.close(); });
    const galleryFullscreen = document.getElementById("galleryFullscreen");
    const galleryViewerContent = document.getElementById("galleryViewerContent");
    if (!document.fullscreenEnabled || !galleryViewerContent.requestFullscreen) {
        galleryFullscreen.disabled = true;
        galleryFullscreen.title = "Vollbild wird vom Browser nicht unterstützt.";
    }
    galleryFullscreen.addEventListener("click", async function () {
        try {
            if (document.fullscreenElement === galleryViewerContent) await document.exitFullscreen();
            else await galleryViewerContent.requestFullscreen();
        } catch (error) {
            $("#galleryViewerMessage").text("Vollbild konnte nicht umgeschaltet werden: " + error.message).addClass("error");
        }
    });
    document.addEventListener("fullscreenchange", function () {
        const active = document.fullscreenElement === galleryViewerContent;
        const label = active ? "Vollbild beenden" : "Vollbild öffnen";
        galleryFullscreen.setAttribute("aria-label", label);
        galleryFullscreen.setAttribute("aria-pressed", String(active));
        galleryFullscreen.title = label;
        galleryFullscreen.querySelector("i").classList.toggle("fa-expand", !active);
        galleryFullscreen.querySelector("i").classList.toggle("fa-compress", active);
        galleryFullscreen.querySelector("span").textContent = active ? "Vollbild beenden" : "Vollbild";
    });
    $("#galleryCompatible").on("click", prepareGalleryMedia);
    $("#galleryReject").on("click", rejectGalleryPhoto);
    $("#galleryViewerPrevious").on("click", function () { moveGalleryViewer(-1); });
    $("#galleryViewerNext").on("click", function () { moveGalleryViewer(1); });
    galleryViewer.addEventListener("close", function () {
        if (document.fullscreenElement === galleryViewerContent)
            document.exitFullscreen().catch(function (error) {
                $("#galleryError").text("Vollbild konnte nicht beendet werden: " + error.message).removeClass("hidden");
            });
        clearGalleryMedia();
        gallerySelection = -1;
    });
    galleryViewer.addEventListener("keydown", function (event) {
        if (event.key === "Escape" && document.fullscreenElement === galleryViewerContent) {
            event.preventDefault();
            document.exitFullscreen().catch(function (error) {
                $("#galleryViewerMessage").text("Vollbild konnte nicht beendet werden: " + error.message).addClass("error");
            });
            return;
        }
        if (event.target.tagName === "VIDEO") return;
        if (event.key === "ArrowLeft" || event.key === "ArrowRight") {
            event.preventDefault();
            moveGalleryViewer(event.key === "ArrowLeft" ? -1 : 1);
        }
    });
    let galleryTouch = null;
    const galleryStage = document.getElementById("galleryStage");
    galleryStage.addEventListener("touchstart", function (event) {
        if (!galleryOnly || event.touches.length !== 1 || event.target.closest("video")) {
            galleryTouch = null;
            return;
        }
        galleryTouch = { x: event.touches[0].clientX, y: event.touches[0].clientY };
    }, { passive: true });
    galleryStage.addEventListener("touchend", function (event) {
        if (!galleryTouch || event.changedTouches.length !== 1 || event.touches.length) {
            galleryTouch = null;
            return;
        }
        const dx = event.changedTouches[0].clientX - galleryTouch.x;
        const dy = event.changedTouches[0].clientY - galleryTouch.y;
        galleryTouch = null;
        if (Math.abs(dx) >= 60 && Math.abs(dx) > Math.abs(dy) * 1.5)
            moveGalleryViewer(dx < 0 ? 1 : -1);
    }, { passive: true });
    galleryStage.addEventListener("touchcancel", function () { galleryTouch = null; }, { passive: true });

    const mediaLists = {
        preview: { page: 1, opened: new Set() },
        run: { page: 1, opened: new Set() }
    };
    let mediaRows = [];
    const mediaPageSize = 25;

    function renderMediaList(key) {
        const list = $(".media-list[data-media-list='" + key + "']");
        const state = mediaLists[key];
        const query = list.find(".media-search").val().toString().trim().toLocaleLowerCase("de-DE");
        const filter = list.find(".media-filter").val();
        function status(row) {
            if (!row.entry) return "failed";
            return (key === "run" && row.result?.status) || (row.entry.warning ? "warning" : "ready");
        }
        const matches = mediaRows.filter(row => (!query || row.search.includes(query))
            && (filter === "all" || (filter === "warning" ? Boolean(row.entry?.warning) : status(row) === filter)));
        const pages = Math.max(1, Math.ceil(matches.length / mediaPageSize));
        state.page = Math.max(1, Math.min(state.page, pages));
        const start = (state.page - 1) * mediaPageSize;
        const number = value => value.toLocaleString("de-DE");
        list.find(".media-list-count").text(matches.length
            ? number(start + 1) + "–" + number(Math.min(start + mediaPageSize, matches.length)) + " von "
                + number(matches.length) + " Dateien" + (matches.length !== mediaRows.length ? " · insgesamt " + number(mediaRows.length) : "")
            : "0 Treffer · insgesamt " + number(mediaRows.length) + " Dateien");
        list.find(".media-page-number").text("Seite " + number(state.page) + " / " + number(pages));
        list.find(".media-previous").prop("disabled", state.page === 1);
        list.find(".media-next").prop("disabled", state.page === pages);
        const items = list.find(".media-list-items");
        const scrollTop = items.scrollTop();
        items.empty();
        if (!matches.length) {
            items.append($("<div>", { class: "media-list-empty" }).text(mediaRows.length
                ? "Keine Dateien passen zur Suche oder zum Filter." : "Noch keine Dateien vorbereitet."));
        }
        const labels = { ready: "Bereit", warning: "Hinweis", failed: "Fehler", skipped: "Übersprungen", success: "Erfolgreich" };
        matches.slice(start, start + mediaPageSize).forEach(row => {
            const entry = row.entry;
            const source = entry?.source || row.result.source;
            const destination = (key === "run" && row.result?.destination) || entry?.destination;
            const name = source.split(/[\\/]/).pop();
            const currentStatus = status(row);
            const video = /\.(mp4|mov|m4v|3gp|3g2|mkv|webm|avi|wmv|mpg|mpeg|mts|m2ts|ogv)$/i.test(name);
            const detail = $("<details>", { class: "media-file" }).prop("open", state.opened.has(source));
            detail.append($("<summary>").append(
                $("<i>", { class: "fa-solid " + (video ? "fa-file-video" : "fa-file-image") + " media-file-icon", "aria-hidden": "true" }),
                $("<span>", { class: "media-file-title" }).append($("<strong>", { title: name }).text(name),
                    $("<small>").text(entry ? entry.date + " · " + mediaSize(entry.length) : "Nicht vorbereitet")),
                $("<span>", { class: "media-file-status " + currentStatus }).text(labels[currentStatus]),
                $("<i>", { class: "fa-solid fa-chevron-right media-file-chevron", "aria-hidden": "true" })));
            const fields = $("<dl>", { class: "media-file-details" });
            function field(label, value) {
                if (value) fields.append($("<dt>").text(label), $("<dd>").text(value));
            }
            field("Quelle", source);
            field("Ziel", destination);
            field("Datumsquelle", entry?.dateSource);
            field("Hinweis", entry?.warning);
            field("Ergebnis", row.result?.message);
            detail.append(fields).on("toggle", function () {
                if (this.open) state.opened.add(source); else state.opened.delete(source);
            });
            items.append(detail);
        });
        items.scrollTop(scrollTop);
    }

    $(".media-search, .media-filter").on("input change", function () {
        const key = $(this).closest(".media-list").attr("data-media-list");
        mediaLists[key].page = 1;
        $(this).closest(".media-list").find(".media-list-items").scrollTop(0);
        renderMediaList(key);
    });
    $(".media-previous, .media-next").on("click", function () {
        const key = $(this).closest(".media-list").attr("data-media-list");
        mediaLists[key].page += $(this).hasClass("media-next") ? 1 : -1;
        renderMediaList(key);
        $(this).closest(".media-list").find(".media-list-items").scrollTop(0);
    });

    function photoInputs() {
        return $(".photo-input").map(function () { return $(this).val().toString().trim(); }).get();
    }

    function photoChanged() {
        photoDirty = true;
        $("#photoApply").prop("disabled", true);
        $("#photoNext").prop("disabled", true);
        $("#photoMessage").text("Eingaben geändert. Bitte eine neue Vorschau erstellen.");
    }

    $("#photoInputs").on("input", ".photo-input", photoChanged);
    $("#photoOutput").on("input", photoChanged);
    function addPhotoInput(path) {
        const id = "photoInputExtra" + (++photoInputCounter);
        const input = $("<input>", { id, class: "photo-input", type: "text", required: true, autocomplete: "off", placeholder: "/pfad/zu/medien oder smb://server/freigabe" }).val(path || "");
        const browse = $("<button>", { type: "button", class: "browse-folder", "data-target": id, "aria-label": "Medienordner auswählen" })
            .append($("<i>", { class: "fa-solid fa-folder-open", "aria-hidden": "true" }));
        const remove = $("<button>", { type: "button", class: "button button-outline button-small", "aria-label": "Medienordner entfernen" }).text("Entfernen");
        $("#photoInputs").append($("<div>", { class: "input-path-row" }).append(
            $("<div>", { class: "input-wrap path-input" }).append($("<i>", { class: "fa-regular fa-folder-open", "aria-hidden": "true" }), input, browse), remove));
        remove.on("click", function () { $(this).closest(".input-path-row").remove(); photoChanged(); });
        return input;
    }

    $("#addPhotoInput").on("click", function () {
        const input = addPhotoInput("");
        photoChanged();
        input.trigger("focus");
    });

    function renderPhotos(data) {
        const previousState = photoSnapshot?.state;
        photoSnapshot = data;
        const previewing = data.state === "previewing";
        const running = previewing || data.state === "applying";
        $("#photoForm :input, #photoMode").prop("disabled", running || photoBusy);
        $("#photoApply").prop("disabled", running || photoBusy || photoDirty || data.state !== "ready" || !data.entries.length);
        $("#photoNext").prop("disabled", photoDirty || data.state !== "ready" || !data.entries.length);
        $("#photoMessage").text(data.message || "Noch keine Vorschau erstellt.");
        if (previousState !== data.state) {
            if (data.state === "previewing" || data.state === "ready") activateMediaStep("photoResults");
            else if (data.state === "applying" || data.state === "completed" || (data.state === "error" && data.planId))
                activateMediaStep("mediaRun");
        }
        const bytes = data.entries.reduce((sum, entry) => sum + entry.length, 0);
        const failed = data.log.filter(item => item.status === "failed").length;
        $("#photoSummary").text(mediaInventory(data));
        $("#photoRunSummary").text(data.entries.length + " vorbereitet · " + mediaSize(bytes)
            + " · " + failed + " Fehler. " + mediaInventory(data));
        const scanning = previewing && data.total === null;
        $("#photoPhase").text(scanning ? "Bestand ermitteln" : previewing ? "Datumsangaben prüfen"
            : data.state === "ready" ? "Vorschau bereit" : data.state === "applying" ? "Medien einsortieren"
            : data.state === "completed" ? "Einsortieren abgeschlossen" : data.state === "error" ? "Verarbeitung fehlgeschlagen" : "Bestand und Fortschritt");
        const done = data.state === "ready" ? data.total : data.processed;
        $("#photoProcessed").text(done || 0);
        $("#photoTotal").text(data.total === null ? "–" : data.total);
        $("#photoProgressLabel").text(data.planId && data.state !== "ready" ? "Dateien verarbeitet (inkl. Übersprungen/Fehler)" : "Dateien geprüft");
        $("#photoPercentage").text(data.total === null ? "–" : Math.round(100 * (done || 0) / Math.max(1, data.total)) + " %");
        $("#photoCurrent").text(data.currentSource ? "Aktuelle Datei: " + data.currentSource : "");
        $("#photoCancel").toggleClass("hidden", !previewing).prop("disabled", false);
        const progress = $("#photoProgress");
        if (scanning) progress.removeAttr("value");
        else progress.attr("max", Math.max(1, data.total || 0)).val(done || 0);
        const results = new Map(data.log.map(item => [item.source, item]));
        const sources = new Set(data.entries.map(entry => entry.source));
        mediaRows = data.entries.map(entry => ({ entry, result: results.get(entry.source) }))
            .concat(data.log.filter(item => !sources.has(item.source)).map(result => ({ entry: null, result })));
        mediaRows.forEach(row => {
            row.search = [row.entry?.source, row.entry?.destination, row.entry?.date, row.entry?.dateSource,
                row.entry?.warning, row.result?.source, row.result?.destination, row.result?.message]
                .filter(Boolean).join(" ").toLocaleLowerCase("de-DE");
        });
        renderMediaList("preview");
        renderMediaList("run");
        if (photoPoll) clearTimeout(photoPoll);
        photoPoll = running ? setTimeout(refreshPhoto, 1000) : null;
    }

    function refreshPhoto() {
        if (photoDirty && !["applying", "previewing"].includes(photoSnapshot?.state)) return;
        const version = photoVersion;
        get("PhotoStatus").done(function (data) {
            if (version !== photoVersion) return;
            if (!photoDirty && data.inputs.length && (!photoSnapshot || photoSnapshot.planId !== data.planId)) {
                $("#photoInputs").empty();
                data.inputs.forEach(function (path, index) {
                    if (index === 0) {
                        const input = $("<input>", { id: "photoInput", class: "photo-input", type: "text", required: true, autocomplete: "off" }).val(path);
                        $("#photoInputs").append($("<div>", { class: "input-path-row" }).append($("<div>", { class: "input-wrap path-input" })
                            .append($("<i>", { class: "fa-regular fa-folder-open", "aria-hidden": "true" }), input,
                                $("<button>", { type: "button", class: "browse-folder", "data-target": "photoInput", "aria-label": "Medienordner auswählen" }).append($("<i>", { class: "fa-solid fa-folder-open", "aria-hidden": "true" })))));
                    } else addPhotoInput(path);
                });
                $("#photoOutput").val(data.output);
            }
            renderPhotos(data);
        }).fail(function (xhr) {
            if (version !== photoVersion) return;
            $("#photoMessage").text(errorText(xhr));
            if (["applying", "previewing"].includes(photoSnapshot?.state)) photoPoll = setTimeout(refreshPhoto, 1000);
        });
    }

    $("#photoForm").on("submit", async function (event) {
        event.preventDefault();
        if (!await validateForm(this)) return;
        photoVersion++;
        photoBusy = true;
        Object.values(mediaLists).forEach(list => { list.page = 1; list.opened.clear(); });
        $("#photoForm :input, #photoApply").prop("disabled", true);
        $("#photoMessage").text("Medien werden gelesen und geprüft …");
        activateMediaStep("photoResults");
        post("PhotoPreview", { inputs: photoInputs(), output: $("#photoOutput").val().toString().trim() })
            .done(function (data) { photoDirty = false; photoBusy = false; renderPhotos(data); })
            .fail(function (xhr) {
                photoBusy = false;
                photoDirty = true;
                $("#photoForm :input").prop("disabled", false);
                $("#photoResults").addClass("hidden");
                $("#photoMessage").text(errorText(xhr));
            });
    });

    $("#photoCancel").on("click", function () {
        photoVersion++;
        $(this).prop("disabled", true);
        post("PhotoCancelPreview").done(renderPhotos).fail(function (xhr) {
            $("#photoMessage").text(errorText(xhr));
            refreshPhoto();
        });
    });

    $("#photoApply").on("click", async function () {
        if (!photoSnapshot || photoDirty || photoBusy) return;
        const move = $("#photoMode").val() === "move";
        if (!await showDialog(move ? "Medien verschieben?" : "Medien kopieren?",
            mediaInventory(photoSnapshot) + "\n" + photoSnapshot.entries.length + " Medien ("
            + mediaSize(photoSnapshot.entries.reduce((sum, entry) => sum + entry.length, 0)) + ") werden nach Tagen einsortiert. "
            + (move ? "Die Originale werden nach geprüfter Kopie entfernt." : "Die Originale bleiben erhalten.")
            + "\n\nIdentische Dateien werden übersprungen; unterschiedliche Inhalte erhalten _2, _3 usw.",
            move ? "Verschieben" : "Kopieren", move)) return;
        if (photoDirty || photoBusy) return;
        photoVersion++;
        photoBusy = true;
        $("#photoApply, #photoForm :input, #photoMode").prop("disabled", true);
        post("PhotoApply", { planId: photoSnapshot.planId, move })
            .done(function (data) { photoBusy = false; renderPhotos(data); })
            .fail(function (xhr) { photoBusy = false; $("#photoMessage").text(errorText(xhr)); refreshPhoto(); });
    });

    $("#setupForm").on("submit", async function (event) {
        event.preventDefault();
        if (!await validateForm(this)) return;
        const previousPlan = snapshot?.planPath;
        const previousHash = snapshot?.planHash;
        const limit = $("#limit").val().toString().trim();
        const data = {
            input: inputPaths()[0],
            inputs: inputPaths(),
            output: $("#outputPath").val().toString().trim(),
            planPath: $("#planPath").val().toString().trim() || null,
            model: $("#model").val().toString().trim(),
            maxPages: Number($("#maxPages").val()),
            limit: limit ? Number(limit) : null,
            reanalyze: $("#reanalyze").is(":checked"),
            expectedPlanPath: previousPlan || null,
            expectedPlanHash: previousHash || null,
            checkExpectedPlan: true
        };
        if (previousPlan) {
            let message = "Der aktuelle Plan bleibt gespeichert.";
            if ($("#editStatus").data("dirty")) message += "\n\nNicht gespeicherte Änderungen gehen verloren.";
            if (!await showDialog("Neue Analyse starten?", message, "Analyse starten", false)) return;
        }
        if (snapshot?.planPath !== previousPlan || snapshot?.planHash !== previousHash || busy(snapshot?.state)) {
            showNotice("Der Arbeitsbereich hat sich geändert. Bitte starte die Analyse erneut.", true);
            return;
        }
        $("#startBtn").prop("disabled", true);
        post("Start", data).done(function (result) {
            estimateStart = Date.now();
            estimateBaseline = 0;
            $("#notice").addClass("hidden");
            render(result, true);
        }).fail(function (xhr) { showNotice(errorText(xhr), true); })
            .always(function () { $("#startBtn").prop("disabled", busy(snapshot?.state)); });
    });

    $("#cancelBtn").on("click", function () {
        post("Cancel").done(function (data) { render(data, false); })
            .fail(function (xhr) { showNotice(errorText(xhr), true); });
    });
    $("#resumeBtn").on("click", function () {
        post("Resume").done(function (data) {
            estimateStart = Date.now();
            estimateBaseline = data.processed;
            $("#notice").addClass("hidden");
            render(data, false);
        }).fail(function (xhr) { showNotice(errorText(xhr), true); });
    });
    $("#search").on("input", renderList);
    $(".filter").on("click", function () {
        filter = $(this).data("filter");
        $(".filter").removeClass("active");
        $(this).addClass("active");
        renderList();
    });
    $("#editCategoryGroup").on("change", function () {
        const entry = snapshot.entries[selected];
        const options = snapshot.categories.slice();
        if (!options.includes(entry.category)) options.push(entry.category);
        renderCategoryOptions(options, snapshot.categories, $(this).val(), null);
        $("#editStatus").text("Nicht gespeichert").data("dirty", true);
    });
    $("#categoryTree").on("change", "input[name='categoryTreeChoice']", function () {
        const category = this.value;
        const options = snapshot.categories.slice();
        const entry = snapshot.entries[selected];
        if (!options.includes(entry.category)) options.push(entry.category);
        renderCategoryOptions(options, snapshot.categories, categoryGroup(category), category);
        $("#editStatus").text("Nicht gespeichert").data("dirty", true);
        renderDetail(false);
        $("#categoryTree input").filter(function () { return this.value === category; }).trigger("focus");
    });
    $("#editCategory, #editFileName, #remember, #reviewed, #taxYear, input[name='taxDecision']").on("input change", function () {
        $("#editStatus").text("Nicht gespeichert").data("dirty", true);
    });
    $("#editFileName").on("input", function () {
        if (!taxYearEdited) $("#taxYear").val(taxYearFromFilename());
    });
    $("#taxYear").on("input", function () { taxYearEdited = true; });
    $("input[name='taxDecision']").on("change", function () {
        updateTaxYearControl(!busy(snapshot?.state) && snapshot?.state !== "applied");
    });
    $("#editForm").on("submit", async function (event) {
        event.preventDefault();
        if (saving) return;
        if (categoryView === "tree" && !$("#categoryTree input:checked").length) {
            await showDialog("Eingabe prüfen", "Kategorie\n\nBitte wähle eine Kategorie aus.", "Verstanden", false, true);
            $("#categoryTree input").first().trigger("focus");
            return;
        }
        if (!await validateForm(this)) return;
        const request = {
            index: selected,
            category: $("#editCategory").val(),
            fileName: $("#editFileName").val().toString().trim(),
            remember: $("#remember").is(":checked"),
            reviewed: $("#reviewed").is(":checked"),
            taxConfirmed: $('input[name="taxDecision"]:checked').val() === "yes" ? true
                : $('input[name="taxDecision"]:checked').val() === "no" ? false : null,
            taxYear: $('input[name="taxDecision"]:checked').val() === "yes" ? Number($("#taxYear").val()) : null
        };
        saving = true;
        render(snapshot, false);
        post("Save", request).done(function (data) {
            saving = false;
            $("#editStatus").data("dirty", false);
            render(data, true);
            $("#notice").addClass("hidden");
            const next = adjacentDocument(1);
            if (next === undefined) $("#editStatus").text(data.message);
            else {
                selectDocument(next);
                $("#editStatus").text("Vorheriges Dokument: " + data.message);
            }
        }).fail(function (xhr) { showNotice(errorText(xhr), true); })
            .always(function () {
                saving = false;
                render(snapshot, false);
            });
    });
    $("#applyForm").on("submit", async function (event) {
        event.preventDefault();
        if (applyingRequest) return;
        if ($("#editStatus").data("dirty")) { showNotice("Bitte speichere oder verwirf zuerst die Änderung am Dokument.", true); return; }
        if (!await validateForm(this)) return;
        const output = $("#finalOutputPath").val().toString().trim();
        if (!output) { showNotice("Bitte einen Archivordner angeben.", true); return; }
        const fingerprint = planFingerprint(snapshot);
        const expectedPlan = { expectedPlanPath: snapshot.planPath, expectedPlanHash: snapshot.planHash };
        const move = $("#applyMode").val() === "move";
        let prompt = move
            ? "Dateien wirklich verschieben? Die Originale werden aus dem Eingabeordner entfernt. Bei Fehlern kann der Vorgang teilweise abgeschlossen sein."
            : "Den geprüften Plan jetzt ausführen und die Dateien ins Archiv kopieren?";
        prompt += "\n\nArchivordner: " + output;
        if (snapshot.processed < snapshot.total || snapshot.failed > 0) {
            prompt = "Achtung: Der Plan ist unvollständig oder enthält Fehler. Nur die " + snapshot.entries.length
                + " gespeicherten Dokumente werden verarbeitet.\n\n" + prompt;
        }
        if (snapshot.skipped > 0)
            prompt = snapshot.skipped + " bereits analysierte Dateien sind nicht in diesem Plan enthalten; ihre Vorschläge stehen in den ursprünglichen Plänen.\n\n" + prompt;
        const futureCount = snapshot.entries.filter(futureDate).length;
        if (futureCount) prompt = "Achtung: " + futureCount + " Dokumente haben ein Datum in der Zukunft. Bitte prüfe, ob es zum Dokument passt.\n\n" + prompt;
        const taxCount = snapshot.entries.filter(entry => entry.taxConfirmed === true).length;
        const taxPending = snapshot.entries.filter(entry => entry.taxSuggested === true && entry.taxConfirmed == null).length;
        if (taxCount) prompt = taxCount + " bestätigte Dokumente werden zusätzlich im Steuerbereich abgelegt.\n\n" + prompt;
        if (taxPending) prompt = taxPending + " Steuerhinweise sind noch ungeprüft und werden nicht zusätzlich abgelegt.\n\n" + prompt;
        if (!await showDialog(move ? "Dateien verschieben?" : "Plan ausführen?", prompt,
            move ? "Dateien verschieben" : "Plan ausführen", move)) return;
        if (fingerprint !== planFingerprint(snapshot) || output !== $("#finalOutputPath").val().toString().trim()
            || move !== ($("#applyMode").val() === "move")) {
            showNotice("Der Plan hat sich geändert. Bitte prüfe ihn vor der Ausführung erneut.", true);
            return;
        }
        applyingRequest = true;
        $("#applyBtn").prop("disabled", true);
        $("#notice").addClass("hidden");
        post("Apply", { move: move, output: output, ...expectedPlan }).done(function (data) {
            render(data, true);
        }).fail(function (xhr) {
            get("Status").done(function (data) {
                render(data, false);
                if (data.state !== "apply-error") showNotice(errorText(xhr), true);
            }).fail(function () { showNotice(errorText(xhr), true); });
        })
            .always(function () { applyingRequest = false; if (snapshot) render(snapshot, false); });
    });
    $("#fillDatesBtn").on("click", async function () {
        if ($("#editStatus").data("dirty")) { showNotice("Bitte speichere oder verwirf zuerst die Änderung am Dokument.", true); return; }
        const fingerprint = planFingerprint(snapshot);
        const expectedPlan = { expectedPlanPath: snapshot.planPath, expectedPlanHash: snapshot.planHash };
        const confirmed = await showDialog("Fehlende Daten ergänzen?",
            "Für Einträge ohne Datum werden das Änderungsdatum der Datei, der ursprüngliche Dateiname und zuletzt das Erstellungsdatum geprüft. Nicht verfügbare oder zukünftige Ersatzdaten werden übersprungen.\n\n"
            + "Die gefundenen Ersatzdaten werden im Plan gespeichert und zur Prüfung markiert. Sie sind nicht unbedingt Dokumentdaten. Es findet keine erneute KI-Analyse statt.",
            "Daten ergänzen", false);
        if (!confirmed) return;
        if (fingerprint !== planFingerprint(snapshot)) {
            showNotice("Der Plan hat sich geändert. Bitte prüfe ihn erneut.", true);
            return;
        }
        $("#fillDatesBtn").prop("disabled", true);
        post("FillMissingDates", expectedPlan).done(function (data) {
            render(data, false);
            showNotice(data.message, false);
        }).fail(function (xhr) { showNotice(errorText(xhr), true); poll(); });
    });
    function loadPlans() {
        const list = $("#recentPlans").empty().text("Lade Pläne …");
        get("Plans").done(function (plans) {
            list.empty();
            if (!plans.length) { list.text("Noch keine automatisch gespeicherten Pläne."); return; }
            plans.forEach(function (plan) {
                const row = $("<div>", { class: "recent-plan-row" });
                const current = snapshot?.planPath === plan.path;
                const open = $("<button>", { type: "button", class: "recent-plan" })
                    .toggleClass("current", current)
                    .append($("<span>", { class: "recent-plan-path" }).text(plan.path))
                    .on("click", function () { $("#loadPath").val(plan.path); })
                    .on("dblclick", function () {
                        $("#loadPath").val(plan.path);
                        document.getElementById("loadForm").requestSubmit();
                    });
                if (current) open.attr("aria-current", "true")
                    .append($("<span>", { class: "recent-plan-badge" }).text("Geladen"));
                const remove = $("<button>", {
                    type: "button", class: "button button-outline button-small delete-plan",
                    "aria-label": "Plan löschen: " + plan.path, title: "Plan löschen"
                }).append($("<i>", { class: "fa-regular fa-trash-can", "aria-hidden": "true" }))
                    .on("click", async function () {
                        const previousPlan = snapshot?.planPath;
                        const previousHash = snapshot?.planHash;
                        let prompt = "Diesen Plan endgültig löschen?\n\n" + plan.path
                            + "\n\nDie Quelldateien bleiben erhalten. Dokumente können weiterhin als analysiert gelten, wenn sie in anderen Plänen vorkommen.";
                        if (snapshot?.planPath === plan.path && $("#editStatus").data("dirty"))
                            prompt += "\n\nNicht gespeicherte Änderungen gehen verloren.";
                        if (!await showDialog("Plan löschen?", prompt, "Plan löschen", true)) return;
                        if (snapshot?.planPath !== previousPlan || snapshot?.planHash !== previousHash || busy(snapshot?.state)) {
                            $("#planMessage").removeClass("hidden").addClass("error")
                                .text("Der Arbeitsbereich hat sich geändert. Bitte prüfe den Plan erneut.");
                            return;
                        }
                        list.find("button").prop("disabled", true);
                        const deletingCurrent = snapshot?.planPath === plan.path;
                        post("DeletePlan", { planPath: plan.path, expectedPlanPath: previousPlan || null,
                            expectedPlanHash: previousHash || null }).done(function (data) {
                            if ($("#loadPath").val() === plan.path) $("#loadPath").val("");
                            if (deletingCurrent) $("#editStatus").data("dirty", false);
                            render(data, deletingCurrent);
                            $("#planMessage").removeClass("hidden error").text("Plan gelöscht. Dokumente und Archivdateien bleiben erhalten.");
                            loadPlans();
                        }).fail(function (xhr) {
                            $("#planMessage").removeClass("hidden").addClass("error").text(errorText(xhr));
                            list.find("button").prop("disabled", false);
                        });
                    });
                row.append(open, remove);
                list.append(row);
            });
            list.find("button").prop("disabled", busy(snapshot?.state) || saving);
        }).fail(function (xhr) { list.text(errorText(xhr)); });
    }
    $("#openPlan").on("click", function () {
        activateStep("analyse", true);
        $("#loadPath").trigger("focus");
    });
    $("#loadForm").on("submit", async function (event) {
        event.preventDefault();
        if (!await validateForm(this)) return;
        $("#planMessage").addClass("hidden").text("");
        post("Load", { planPath: $("#loadPath").val().toString().trim() })
            .done(function (data) {
                $("#inputPath").val(data.inputs[0] || data.input);
                $("#inputPaths .input-path-row").slice(1).remove();
                data.inputs.slice(1).forEach(path => addInputPath(path));
                $("#countResult").text("Noch nicht gezählt");
                $("#outputPath").val(data.output).trigger("input");
                $("#model").val(data.model);
                $("#maxPages").val(data.maxPages);
                $("#limit").val(data.limit || "");
                $("#reanalyze").prop("checked", !!data.reanalyze);
                $("#notice").addClass("hidden");
                render(data, true);
                activateStep("plan", true);
            }).fail(function (xhr) { $("#planMessage").removeClass("hidden").addClass("error").text(errorText(xhr)); });
    });

    function loadRules() {
        const list = $("#rulesList").empty().text("Lade Regeln …");
        get("Rules").done(function (rules) {
            list.empty();
            if (!rules.length) { list.text("Noch keine Korrekturen gespeichert."); return; }
            rules.forEach(function (rule) {
                const item = $("<div>", { class: "rule-item" });
                const details = $("<div>");
                details.append($("<strong>").text(rule.suggestedTitle));
                details.append($("<p>").text(rule.suggestedCategory + " → " + rule.targetCategory + " · " + rule.targetTitle));
                const remove = $("<button>", { type: "button", class: "button button-outline button-small" })
                    .text("Entfernen").on("click", async function () {
                        if (!await showDialog("Regel entfernen?", "Diese Zuordnungsregel wird dauerhaft entfernt.",
                            "Regel entfernen", true)) return;
                        post("DeleteRule", { suggestedCategory: rule.suggestedCategory, suggestedTitle: rule.suggestedTitle })
                            .done(loadRules).fail(function (xhr) { list.text(errorText(xhr)); });
                    });
                item.append(details, remove);
                list.append(item);
            });
        }).fail(function (xhr) { list.text(errorText(xhr)); });
    }
    $("#openRulesDialog").on("click", function () {
        document.getElementById("rulesDialog").showModal();
        loadRules();
    });
    $("#closeRulesDialog").on("click", function () { document.getElementById("rulesDialog").close(); });

    let editingCategory = null;
    let categoryTarget = null;
    let categoryListSignature = null;

    function resetCategoryForm() {
        editingCategory = null;
        $("#categoryName").val("");
        $("#categoryNameLabel").text("Neue Kategorie");
        $("#saveCategory").text("Hinzufügen");
        $("#cancelCategoryEdit").addClass("hidden");
    }

    function renderCategories() {
        const list = $("#categoriesList").empty();
        (snapshot?.categories || []).slice().sort(categoryCollator.compare).forEach(function (category) {
            const row = $("<div>", { class: "category-row" }).append($("<strong>").text(category));
            const locked = category === "Sonstiges";
            row.append($("<button>", { type: "button", class: "button button-outline button-small",
                "aria-label": "Kategorie bearbeiten: " + category }).text("Bearbeiten").prop("disabled", locked)
                .on("click", function () {
                    editingCategory = category;
                    $("#categoryNameLabel").text("Kategorie umbenennen");
                    $("#categoryName").val(category).trigger("focus");
                    $("#saveCategory").text("Speichern");
                    $("#cancelCategoryEdit").removeClass("hidden");
                    $("#categoryMessage").addClass("hidden");
                }));
            row.append($("<button>", { type: "button", class: "button button-outline button-small",
                "aria-label": "Kategorie entfernen: " + category }).text("Entfernen").prop("disabled", locked)
                .on("click", async function () {
                    if (!await showDialog("Kategorie entfernen?", "„" + category
                        + "“ wird aus der Kategorienliste entfernt. Bestehende Pläne, Dokumente und Regeln bleiben unverändert.",
                        "Kategorie entfernen", true)) return;
                    post("DeleteCategory", { name: category }).done(function (data) {
                        render(data, false);
                        if (editingCategory === category) resetCategoryForm();
                        renderCategories();
                        $("#categoryMessage").removeClass("hidden error").text("Kategorie entfernt.");
                    }).fail(function (xhr) { $("#categoryMessage").removeClass("hidden").addClass("error").text(errorText(xhr)); });
                }));
            list.append(row);
        });
        categoryListSignature = JSON.stringify(snapshot?.categories || []);
    }

    function selectAddedCategory(name, target) {
        if (target && snapshot?.planPath === target.plan && snapshot.entries[selected]?.source === target.source) {
            const options = snapshot.categories.slice();
            const current = snapshot.entries[selected].category;
            if (!options.includes(current)) options.push(current);
            renderCategoryOptions(options, snapshot.categories, categoryGroup(name), name);
            $("#editCategory").val(name).trigger("change");
            renderDetail(false);
        }
    }

    $(".open-categories").on("click", function () {
        categoryTarget = $(this).closest("#editForm").length
            ? { plan: snapshot?.planPath, source: snapshot?.entries[selected]?.source } : null;
        resetCategoryForm();
        $("#categoryMessage").addClass("hidden").text("");
        renderCategories();
        document.getElementById("categoriesDialog").showModal();
    });
    $("#closeCategoriesDialog").on("click", function () { document.getElementById("categoriesDialog").close(); });
    $("#cancelCategoryEdit").on("click", resetCategoryForm);
    $("#categoryForm").on("submit", async function (event) {
        event.preventDefault();
        if (!await validateForm(this)) return;
        const name = $("#categoryName").val().toString().trim().normalize("NFC");
        const previous = editingCategory;
        const target = categoryTarget;
        $("#saveCategory").prop("disabled", true);
        post("SaveCategory", { name: name, previousName: previous }).done(function (data) {
            render(data, false);
            if (previous === null) selectAddedCategory(name, target);
            resetCategoryForm();
            renderCategories();
            $("#categoryMessage").removeClass("hidden error").text(previous === null ? "Kategorie hinzugefügt." : "Kategorie umbenannt.");
        }).fail(function (xhr) { $("#categoryMessage").removeClass("hidden").addClass("error").text(errorText(xhr)); })
            .always(function () { $("#saveCategory").prop("disabled", false); });
    });
    $("#acceptCategorySuggestion").on("click", function () {
        const entry = snapshot?.entries[selected];
        if (!entry?.categorySuggestion) return;
        const suggestion = entry.categorySuggestion.normalize("NFC");
        const target = { plan: snapshot.planPath, source: entry.source };
        const existing = snapshot.categories.find(category => category.toLowerCase() === suggestion.toLowerCase());
        if (existing) { selectAddedCategory(existing, target); return; }
        $("#acceptCategorySuggestion").prop("disabled", true);
        post("SaveCategory", { name: suggestion, previousName: null }).done(function (data) {
            render(data, false);
            selectAddedCategory(suggestion, target);
            showNotice("Kategorie hinzugefügt und ausgewählt. Bitte die Änderung am Dokument speichern.", false);
        }).fail(function (xhr) { showNotice(errorText(xhr), true); })
            .always(function () { $("#acceptCategorySuggestion").prop("disabled", busy(snapshot?.state) || snapshot?.state === "applied"); });
    });

    if (!galleryOnly) { loadPlans(); poll(); }
    window.setInterval(poll, 1500);
});
