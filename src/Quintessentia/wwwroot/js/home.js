(() => {
    const form = document.getElementById('audioForm');
    const input = document.getElementById('audioUrl');
    const clear = document.getElementById('clearUrl');
    const settings = document.getElementById('settingsButton');
    const submit = document.getElementById('goButton');
    const cancel = document.getElementById('cancelButton');
    const notice = document.getElementById('cancelNotice');
    const urlError = document.getElementById('urlError');
    const error = document.getElementById('processingError');
    const errorMessage = document.getElementById('errorMessage');
    const writtenResult = document.getElementById('writtenResult');
    const progress = document.getElementById('processingProgress');
    const bar = document.getElementById('progressBar');
    const message = document.getElementById('progressMessage');
    const value = document.getElementById('progressValue');
    const stages = progress.querySelectorAll('.stages li');
    let activeRequest = null;

    settings.hidden = !window.bootstrap;

    function resetFeedback() {
        input.removeAttribute('aria-invalid');
        input.classList.remove('is-invalid');
        urlError.textContent = '';
        notice.textContent = '';
        error.hidden = true;
        writtenResult.hidden = true;
        clear.hidden = !input.value;
    }

    input.addEventListener('input', resetFeedback);
    clear.addEventListener('click', () => {
        input.value = '';
        resetFeedback();
        input.focus();
    });

    function setBusy(busy) {
        input.readOnly = busy;
        settings.disabled = busy;
        submit.hidden = busy;
        clear.hidden = busy || !input.value;
        cancel.hidden = !busy;
        progress.hidden = !busy;
    }

    function resultUrl(episodeId) {
        const result = new URL(form.dataset.resultUrl, location.href);
        result.searchParams.set('episodeId', episodeId);
        return result.href;
    }

    function updateProgress(status) {
        if (status.stage === 'summarized' && status.episodeId) {
            writtenResult.href = resultUrl(status.episodeId);
            writtenResult.hidden = false;
        }
        const step = {
            downloading: 0, downloaded: 0, transcribing: 1, transcribed: 1,
            summarizing: 2, summarized: 2, 'generating-speech': 3
        }[status.stage];
        stages.forEach((stage, index) => {
            if (index === step) stage.setAttribute('aria-current', 'step');
            else stage.removeAttribute('aria-current');
        });
        bar.value = status.progress;
        value.textContent = `${bar.value}%`;
        message.textContent = status.message;
    }

    // The server emits one JSON data line per event. Chunks may split a line or a UTF-8 character.
    async function readProgress(response) {
        if (response.status === 429) {
            return { isError: true, message: 'Too many requests. Wait a minute, then try again.' };
        }
        if (!response.ok || !response.body) throw new Error('Stream unavailable');
        const reader = response.body.getReader();
        const decoder = new TextDecoder();
        let pending = '';
        try {
            while (true) {
                const { value, done } = await reader.read();
                if (done) throw new Error('Stream ended before completion');
                pending += decoder.decode(value, { stream: true });
                const lines = pending.split('\n');
                pending = lines.pop();
                for (const line of lines) {
                    if (!line.startsWith('data:')) continue;
                    const status = JSON.parse(line.slice(5));
                    if (status.isError || status.isComplete) return status;
                    updateProgress(status);
                }
            }
        } finally {
            reader.releaseLock();
        }
    }

    function stop() {
        activeRequest?.abort();
        activeRequest = null;
        setBusy(false);
    }

    cancel.addEventListener('click', () => {
        stop();
        notice.textContent = 'Processing canceled. You can edit the link or try again.';
        input.focus();
    });
    window.addEventListener('pagehide', stop);
    window.addEventListener('pageshow', () => setBusy(false));

    // Keep the regular form POST for browsers that cannot stream progress.
    if (!window.fetch || !window.ReadableStream || !window.AbortController || !window.TextDecoder) return;

    form.noValidate = true;
    form.addEventListener('submit', async event => {
        event.preventDefault();
        if (activeRequest) return;
        input.value = input.value.trim();
        resetFeedback();
        if (!input.validity.valid || !/^https?:\/\/\S+$/i.test(input.value)) {
            urlError.textContent = input.value
                ? 'Enter a full audio link starting with https:// or http://.'
                : 'Paste a link to an MP3 file to get started.';
            input.setAttribute('aria-invalid', 'true');
            input.classList.add('is-invalid');
            input.focus();
            return;
        }

        const request = new AbortController();
        activeRequest = request;
        updateProgress({ message: 'Checking for a saved summary…', progress: 0 });
        setBusy(true);
        cancel.focus();
        try {
            const response = await fetch(form.dataset.streamUrl, {
                method: 'POST', body: new FormData(form), signal: request.signal
            });
            const status = await readProgress(response);
            if (request.signal.aborted) return;
            if (status.isError) {
                errorMessage.textContent = status.message || 'Processing failed. Check the link and try again.';
            } else if (status.episodeId) {
                location.assign(resultUrl(status.episodeId));
                return;
            } else {
                throw new Error('Missing result');
            }
        } catch {
            if (request.signal.aborted) return;
            errorMessage.textContent = 'The connection was interrupted. Check your connection and try again.';
        }
        stop();
        error.hidden = false;
        input.focus();
    });
})();
