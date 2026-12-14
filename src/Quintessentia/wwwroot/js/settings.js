(() => {
    const storageKey = 'azureOpenAISettings';
    const audioForm = document.getElementById('audioForm');
    const modal = document.getElementById('settingsModal');
    const form = document.getElementById('settingsForm');
    const notice = document.getElementById('settingsNotice');
    const feedback = document.getElementById('settingsFeedback');
    const key = document.getElementById('modalKey');
    const speed = document.getElementById('modalTtsSpeedRatio');
    const format = document.getElementById('modalTtsResponseFormat');
    const fields = {
        endpoint: document.getElementById('modalEndpoint'),
        whisperDeployment: document.getElementById('modalWhisperDeployment'),
        gptDeployment: document.getElementById('modalGptDeployment'),
        ttsDeployment: document.getElementById('modalTtsDeployment'),
        ttsSpeedRatio: speed,
        ttsResponseFormat: format
    };

    const hidden = {};
    for (const name of Object.keys(fields)) {
        const input = document.createElement('input');
        input.type = 'hidden';
        input.name = 'settings' + name[0].toUpperCase() + name.slice(1);
        audioForm.append(input);
        hidden[name] = input;
    }

    let apiKey = '';
    let settings = {};

    function updateSpeed() {
        document.getElementById('speedRatioValue').value = speed.valueAsNumber.toFixed(2);
    }

    function showSettings(values) {
        for (const [name, field] of Object.entries(fields)) {
            const value = values[name];
            if (field === speed) {
                const ratio = typeof value === 'string' ? Number(value) : value;
                speed.value = Number.isFinite(ratio) && ratio >= Number(speed.min) && ratio <= Number(speed.max)
                    ? ratio : speed.defaultValue;
            } else {
                field.value = typeof value === 'string' ? value : '';
            }
        }
        if (!format.value) format.selectedIndex = 0;
        updateSpeed();
    }

    function applySettings() {
        settings = {};
        for (const [name, field] of Object.entries(fields)) {
            let value = field.value.trim();
            if (field === speed) value = speed.valueAsNumber === 1 ? null : speed.valueAsNumber;
            if (field === format && value === 'mp3') value = null;
            if (value) settings[name] = value;
            hidden[name].value = value ?? '';
            hidden[name].disabled = !value;
        }
        updateBadge();
    }

    function updateBadge() {
        document.getElementById('customSettingsBadge').classList.toggle(
            'd-none', !apiKey && Object.keys(settings).length === 0);
    }

    function persistSettings() {
        try {
            if (Object.keys(settings).length) {
                localStorage.setItem(storageKey, JSON.stringify(settings));
            } else {
                localStorage.removeItem(storageKey);
            }
            return true;
        } catch {
            return false;
        }
    }

    function loadSettings() {
        let saved;
        try {
            saved = JSON.parse(localStorage.getItem(storageKey));
        } catch {
            notice.textContent = 'Could not load saved settings. Using defaults.';
        }
        if (!saved || typeof saved !== 'object' || Array.isArray(saved)) saved = {};
        showSettings(saved);
        if (!fields.endpoint.validity.valid) fields.endpoint.value = '';
        applySettings();
        if ('key' in saved) {
            const updated = persistSettings();
            if (saved.key) {
                notice.textContent = updated
                    ? 'API keys are no longer saved. Re-enter your key in settings if needed.'
                    : 'Could not remove a previously saved key. Clear this site’s data in your browser.';
            }
        }
    }

    loadSettings();

    // Add the key only when constructing POST data, not as a hidden input.
    audioForm.addEventListener('formdata', event => {
        if (apiKey && audioForm.method === 'post') event.formData.set('settingsKey', apiKey);
    });

    speed.addEventListener('input', updateSpeed);
    modal.addEventListener('show.bs.modal', () => {
        showSettings(settings);
        key.value = apiKey;
        feedback.textContent = '';
    });
    modal.addEventListener('hidden.bs.modal', () => {
        key.value = '';
    });
    window.addEventListener('pagehide', () => {
        apiKey = key.value = '';
        updateBadge();
    });
    form.addEventListener('reset', event => {
        event.preventDefault();
        showSettings({});
        key.value = '';
        feedback.textContent = 'Defaults selected. Save to apply or cancel to keep your previous settings.';
    });
    form.addEventListener('submit', event => {
        event.preventDefault();
        apiKey = key.value.trim();
        applySettings();
        const persisted = persistSettings();
        notice.textContent = '';
        modal.addEventListener('hidden.bs.modal', () => {
            notice.textContent = persisted
                ? 'Settings applied.'
                : 'Settings applied for this page only. Browser storage could not be updated.';
        }, { once: true });
        bootstrap.Modal.getInstance(modal).hide();
    });
})();
