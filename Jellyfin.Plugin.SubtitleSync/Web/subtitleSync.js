/* Subtitle Sync for Jellyfin – adds "Sync subtitles" (and "Undo sync") to the video player's settings menu. */
(function () {
    'use strict';
    if (window.__subtitleSyncLoaded) { return; }
    window.__subtitleSyncLoaded = true;

    var nl = (navigator.language || '').toLowerCase().indexOf('nl') === 0;
    var T = nl ? {
        button: 'Ondertitels synchroniseren',
        undo: 'Synchronisatie ongedaan maken',
        noSubs: 'Zet eerst een ondertitel aan.',
        start: 'Ondertitels synchroniseren…',
        startUndo: 'Synchronisatie ongedaan maken…',
        preparing: 'Opzoeken in Bazarr…',
        queued: 'In de wachtrij…',
        syncing: 'Ondertitels aan het synchroniseren…',
        undoing: 'Bezig met terugzetten…',
        done: 'Klaar!',
        failed: 'Mislukt',
        reload: 'Ondertitels worden opnieuw geladen. Nog niet goed? Herlaad de pagina.',
        busy: 'Er loopt al een synchronisatie.',
        error: 'Kon de actie niet starten.'
    } : {
        button: 'Sync subtitles',
        undo: 'Undo subtitle sync',
        noSubs: 'Turn on a subtitle first.',
        start: 'Syncing subtitles…',
        startUndo: 'Undoing the last sync…',
        preparing: 'Looking it up in Bazarr…',
        queued: 'Waiting in the queue…',
        syncing: 'Syncing subtitles…',
        undoing: 'Undoing…',
        done: 'Done!',
        failed: 'Failed',
        reload: 'Reloading subtitles. Still off? Reload the page.',
        busy: 'A sync is already running.',
        error: 'Could not start.'
    };

    // Server messages are English; translate the common ones.
    var NL_MESSAGES = [
        [/^(\w+): shifted back ([-+0-9.]+) s\.$/, '$1: $2 s teruggezet.'],
        [/^(\w+): shifted ([-+0-9.]+) s, framerate x([0-9.]+)\.$/, '$1: $2 s verschoven, framerate x$3.'],
        [/^(\w+): shifted ([-+0-9.]+) s\.$/, '$1: $2 s verschoven.'],
        [/^This subtitle looks incomplete \((\d+) lines for (\d+) minutes\).*$/, 'Deze ondertitel lijkt onvolledig ($1 regels voor $2 minuten) en kan niet betrouwbaar gesynchroniseerd worden. Kies een andere ondertitel.'],
        [/^Bazarr could not sync this subtitle.*$/, 'Bazarr kon deze ondertitel niet synchroniseren; het bestand is niet aangepast.'],
        [/^This subtitle is embedded.*$/, 'Deze ondertitel zit in het videobestand en kan niet gesynchroniseerd worden. Kies een externe ondertitel.'],
        [/^Bazarr doesn't know this subtitle file.*$/, 'Bazarr kent dit ondertitelbestand niet.'],
        [/^Not found in Bazarr\.$/, 'Niet gevonden in Bazarr.'],
        [/^There is no sync to undo.*$/, 'Er is geen synchronisatie om ongedaan te maken.'],
        [/^The last sync also changed the framerate.*$/, 'De laatste synchronisatie paste ook de framerate aan; dat kan niet automatisch ongedaan gemaakt worden.']
    ];
    function tr(message) {
        if (!nl || !message) { return message || ''; }
        for (var i = 0; i < NL_MESSAGES.length; i++) {
            if (NL_MESSAGES[i][0].test(message)) { return message.replace(NL_MESSAGES[i][0], NL_MESSAGES[i][1]); }
        }
        return message;
    }

    var running = false;

    function api() { return window.ApiClient; }

    function request(method, path, body) {
        var client = api();
        return client.fetch({
            url: client.getUrl(path),
            type: method,
            dataType: method === 'GET' || path.indexOf('SubtitleSync') === 0 ? 'json' : undefined,
            data: body ? JSON.stringify(body) : undefined,
            contentType: body ? 'application/json' : undefined
        });
    }

    /* ---------- progress overlay ---------- */
    var overlay, bar, label;
    function ensureOverlay() {
        if (overlay && document.body.contains(overlay)) { return; }
        overlay = document.createElement('div');
        overlay.className = 'subtitleSyncOverlay';
        overlay.style.cssText = 'position:fixed;left:50%;top:1.5em;transform:translateX(-50%);z-index:100000;' +
            'min-width:18em;max-width:90vw;padding:.8em 1em;border-radius:.6em;background:rgba(0,0,0,.82);' +
            'color:#fff;font-size:.95em;box-shadow:0 4px 16px rgba(0,0,0,.5);pointer-events:none;transition:opacity .3s';
        label = document.createElement('div');
        label.style.cssText = 'margin-bottom:.5em;white-space:normal';
        var track = document.createElement('div');
        track.style.cssText = 'height:6px;border-radius:3px;background:rgba(255,255,255,.2);overflow:hidden';
        bar = document.createElement('div');
        bar.style.cssText = 'height:100%;width:0;border-radius:3px;background:#00a4dc;transition:width .5s';
        track.appendChild(bar);
        overlay.appendChild(label);
        overlay.appendChild(track);
        document.body.appendChild(overlay);
    }

    function show(text, progress, color) {
        ensureOverlay();
        overlay.style.opacity = '1';
        label.textContent = text;
        bar.style.width = Math.max(0, Math.min(100, progress || 0)) + '%';
        bar.style.background = color || '#00a4dc';
    }

    function hideLater(ms) {
        setTimeout(function () { if (overlay && !running) { overlay.style.opacity = '0'; } }, ms);
    }

    /* ---------- sync / undo flow ---------- */
    function currentSession() {
        var client = api();
        return client.getSessions({ deviceId: client.deviceId() }).then(function (sessions) {
            return (sessions || []).filter(function (s) { return s.NowPlayingItem; })[0];
        });
    }

    function subtitleIndex(session) {
        var index = session && session.PlayState ? session.PlayState.SubtitleStreamIndex : null;
        return index == null || index < 0 ? null : index;
    }

    function reloadSubtitles(session, index) {
        // Switch the subtitle off and on again through the remote-control API so the player fetches the new file.
        var path = 'Sessions/' + session.Id + '/Command';
        return request('POST', path, { Name: 'SetSubtitleStreamIndex', Arguments: { Index: '-1' } })
            .then(function () { return new Promise(function (r) { setTimeout(r, 800); }); })
            .then(function () { return request('POST', path, { Name: 'SetSubtitleStreamIndex', Arguments: { Index: String(index) } }); })
            .catch(function () { });
    }

    function poll(jobId, session, index, undo) {
        request('GET', 'SubtitleSync/Jobs/' + jobId).then(function (job) {
            var state = job.State || job.state;
            var progress = job.Progress != null ? job.Progress : job.progress;
            var message = job.Message || job.message || '';
            if (state === 'done') {
                running = false;
                show(T.done + ' ' + tr(message) + ' ' + T.reload, 100, '#52b54b');
                reloadSubtitles(session, index);
                hideLater(7000);
                return;
            }
            if (state === 'failed') {
                running = false;
                show(T.failed + ': ' + tr(message), 100, '#cc3333');
                hideLater(9000);
                return;
            }
            var text = undo ? T.undoing : (state === 'preparing' ? T.preparing : (message.indexOf('queue') >= 0 ? T.queued : T.syncing));
            show(text + (progress > 0 ? ' ' + Math.round(progress) + '%' : ''), Math.max(progress, 3));
            setTimeout(function () { poll(jobId, session, index, undo); }, 1500);
        }).catch(function () {
            setTimeout(function () { poll(jobId, session, index, undo); }, 3000);
        });
    }

    function start(undo) {
        if (running) { show(T.busy, 0); hideLater(2500); return; }
        currentSession().then(function (session) {
            if (!session) { show(T.error, 0, '#cc3333'); hideLater(4000); return; }
            var index = subtitleIndex(session);
            if (index == null) { show(T.noSubs, 0, '#cc3333'); hideLater(4000); return; }
            running = true;
            show(undo ? T.startUndo : T.start, 2);
            var url = 'SubtitleSync/Items/' + session.NowPlayingItem.Id + (undo ? '/Undo' : '') + '?subtitleStreamIndex=' + index;
            return request('POST', url).then(function (job) { poll(job.Id || job.id, session, index, undo); });
        }).catch(function () {
            running = false;
            show(T.error, 0, '#cc3333');
            hideLater(4000);
        });
    }

    /* ---------- items in the player's settings (gear) menu ---------- */
    var settingsClickedAt = 0;
    var undoInfo = null; // promise of { available } for the subtitle being watched

    document.addEventListener('click', function (e) {
        if (e.target && e.target.closest && e.target.closest('.videoOsdBottom .btnVideoOsdSettings')) {
            settingsClickedAt = Date.now();
            undoInfo = currentSession().then(function (session) {
                var index = subtitleIndex(session);
                if (index == null) { return { available: false }; }
                return request('GET', 'SubtitleSync/Items/' + session.NowPlayingItem.Id + '/Undo?subtitleStreamIndex=' + index);
            }).catch(function () { return { available: false }; });
        }
    }, true);

    function makeItem(sample, cls, icon, text, onClick) {
        var item = document.createElement('button');
        item.type = 'button';
        item.className = sample.className + ' ' + cls;
        item.setAttribute('data-id', cls);
        item.innerHTML = '<span class="actionsheetMenuItemIcon listItemIcon listItemIcon-transparent material-icons ' + icon + '" aria-hidden="true"></span>' +
            '<div class="listItemBody actionsheetListItemBody"><div class="listItemBodyText actionSheetItemText"></div></div>';
        item.querySelector('.actionSheetItemText').textContent = text;
        // The action sheet closes itself on any .actionSheetMenuItem click; jellyfin ignores the unknown id.
        item.addEventListener('click', function () { setTimeout(onClick, 0); });
        return item;
    }

    // Jellyfin positions the menu before our items are added, so move it back on screen when it has grown.
    function keepOnScreen(scroller) {
        var dialog = scroller.closest('.actionSheet');
        if (!dialog || !dialog.style.top) { return; } // fullscreen (TV) menus are not positioned
        // offsetWidth/offsetHeight ignore the opening animation; same 20px/10px margins as jellyfin-web.
        var top = Math.min(parseFloat(dialog.style.top), window.innerHeight - dialog.offsetHeight - 20);
        var left = Math.min(parseFloat(dialog.style.left), window.innerWidth - dialog.offsetWidth - 20);
        dialog.style.top = Math.max(top, 10) + 'px';
        dialog.style.left = Math.max(left, 10) + 'px';
    }

    function addMenuItems() {
        if (!settingsClickedAt || Date.now() - settingsClickedAt > 3000) { return; }
        var scrollers = document.querySelectorAll('.actionSheetScroller');
        var scroller = scrollers[scrollers.length - 1];
        if (!scroller || scroller.querySelector('.subtitleSyncMenuItem')) { return; }
        var sample = scroller.querySelector('.actionSheetMenuItem');
        if (!sample) { return; }
        settingsClickedAt = 0; // only the first menu, not the submenus it opens

        scroller.appendChild(makeItem(sample, 'subtitleSyncMenuItem', 'sync', T.button, function () { start(false); }));
        keepOnScreen(scroller);
        if (undoInfo) {
            undoInfo.then(function (info) {
                if (info && info.available && document.body.contains(scroller) && !scroller.querySelector('.subtitleSyncUndoItem')) {
                    scroller.appendChild(makeItem(sample, 'subtitleSyncUndoItem', 'undo', T.undo, function () { start(true); }));
                    keepOnScreen(scroller);
                }
            });
        }
    }

    new MutationObserver(function () {
        if (settingsClickedAt) {
            try { addMenuItems(); } catch (e) { console.error('[SubtitleSync]', e); }
        }
    }).observe(document.body, { childList: true, subtree: true });
})();
