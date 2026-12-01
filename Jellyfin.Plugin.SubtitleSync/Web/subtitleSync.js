/* Subtitle Sync for Jellyfin – adds a "sync subtitles" button to the video player. */
(function () {
    'use strict';
    if (window.__subtitleSyncLoaded) { return; }
    window.__subtitleSyncLoaded = true;

    var nl = (navigator.language || '').toLowerCase().indexOf('nl') === 0;
    var T = nl ? {
        button: 'Ondertitels synchroniseren',
        noSubs: 'Zet eerst een ondertitel aan.',
        start: 'Ondertitels synchroniseren…',
        preparing: 'Opzoeken in Bazarr…',
        queued: 'In de wachtrij…',
        syncing: 'Ondertitels aan het synchroniseren…',
        done: 'Klaar!',
        failed: 'Mislukt',
        reload: 'Ondertitels worden opnieuw geladen. Nog niet goed? Herlaad de pagina.',
        busy: 'Er loopt al een synchronisatie.',
        error: 'Kon de synchronisatie niet starten.'
    } : {
        button: 'Sync subtitles',
        noSubs: 'Turn on a subtitle first.',
        start: 'Syncing subtitles…',
        preparing: 'Looking it up in Bazarr…',
        queued: 'Waiting in the queue…',
        syncing: 'Syncing subtitles…',
        done: 'Done!',
        failed: 'Failed',
        reload: 'Reloading subtitles. Still off? Reload the page.',
        busy: 'A sync is already running.',
        error: 'Could not start the sync.'
    };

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

    /* ---------- sync flow ---------- */
    function currentSession() {
        var client = api();
        return client.getSessions({ deviceId: client.deviceId() }).then(function (sessions) {
            return (sessions || []).filter(function (s) { return s.NowPlayingItem; })[0];
        });
    }

    function reloadSubtitles(session, index) {
        // Switch the subtitle off and on again through the remote-control API so the player fetches the new file.
        var path = 'Sessions/' + session.Id + '/Command';
        return request('POST', path, { Name: 'SetSubtitleStreamIndex', Arguments: { Index: '-1' } })
            .then(function () { return new Promise(function (r) { setTimeout(r, 800); }); })
            .then(function () { return request('POST', path, { Name: 'SetSubtitleStreamIndex', Arguments: { Index: String(index) } }); })
            .catch(function () { });
    }

    function poll(jobId, session, index) {
        request('GET', 'SubtitleSync/Jobs/' + jobId).then(function (job) {
            var state = job.State || job.state;
            var progress = job.Progress != null ? job.Progress : job.progress;
            var message = job.Message || job.message || '';
            if (state === 'done') {
                running = false;
                show(T.done + ' ' + message + ' ' + T.reload, 100, '#52b54b');
                reloadSubtitles(session, index);
                hideLater(7000);
                return;
            }
            if (state === 'failed') {
                running = false;
                show(T.failed + ': ' + message, 100, '#cc3333');
                hideLater(8000);
                return;
            }
            var text = state === 'preparing' ? T.preparing : (message.indexOf('queue') >= 0 ? T.queued : T.syncing);
            show(text + (progress > 0 ? ' ' + Math.round(progress) + '%' : ''), Math.max(progress, 3));
            setTimeout(function () { poll(jobId, session, index); }, 1500);
        }).catch(function () {
            setTimeout(function () { poll(jobId, session, index); }, 3000);
        });
    }

    function startSync() {
        if (running) { show(T.busy, 0); hideLater(2500); return; }
        currentSession().then(function (session) {
            if (!session) { show(T.error, 0, '#cc3333'); hideLater(4000); return; }
            var index = session.PlayState ? session.PlayState.SubtitleStreamIndex : null;
            if (index == null || index < 0) { show(T.noSubs, 0, '#cc3333'); hideLater(4000); return; }
            running = true;
            show(T.start, 2);
            return request('POST', 'SubtitleSync/Items/' + session.NowPlayingItem.Id + '?subtitleStreamIndex=' + index)
                .then(function (job) { poll(job.Id || job.id, session, index); });
        }).catch(function () {
            running = false;
            show(T.error, 0, '#cc3333');
            hideLater(4000);
        });
    }

    /* ---------- button in the player ---------- */
    function syncVisibility(ours, subtitlesButton) {
        ours.classList.toggle('hide', subtitlesButton.classList.contains('hide'));
    }

    function addButton() {
        var buttons = document.querySelectorAll('.videoOsdBottom .btnSubtitles');
        buttons.forEach(function (subtitlesButton) {
            var bar = subtitlesButton.parentElement;
            if (!bar || bar.querySelector('.btnSubtitleSync')) { return; }
            // Place it right before the settings (gear) button; fall back to next to the subtitles button.
            var settingsButton = bar.querySelector('.btnVideoOsdSettings');
            // Plain button: jellyfin-web's webcomponents polyfill breaks createElement(tag, { is: … }).
            var btn = document.createElement('button');
            btn.type = 'button';
            btn.className = 'btnSubtitleSync autoSize paper-icon-button-light';
            btn.title = T.button;
            btn.setAttribute('aria-label', T.button);
            btn.innerHTML = '<span class="xlargePaperIconButton material-icons sync" aria-hidden="true"></span>';
            btn.addEventListener('click', function (e) { e.preventDefault(); e.stopPropagation(); startSync(); });
            if (settingsButton) {
                settingsButton.insertAdjacentElement('beforebegin', btn);
            } else {
                subtitlesButton.insertAdjacentElement('afterend', btn);
            }
            syncVisibility(btn, subtitlesButton);
            new MutationObserver(function () { syncVisibility(btn, subtitlesButton); })
                .observe(subtitlesButton, { attributes: true, attributeFilter: ['class'] });
        });
    }

    function safeAddButton() {
        try { addButton(); } catch (e) { console.error('[SubtitleSync]', e); }
    }

    var pending = false;
    new MutationObserver(function () {
        if (pending) { return; }
        pending = true;
        setTimeout(function () { pending = false; safeAddButton(); }, 250);
    }).observe(document.body, { childList: true, subtree: true });
    safeAddButton();
})();
