(() => {
    const player = document.getElementById('summary-player');
    if (player) {
        const status = document.getElementById('playback-status');
        const showError = () => {
            status.textContent = 'Playback failed. Try downloading the summary to listen in another player.';
        };
        player.addEventListener('error', showError);
        player.addEventListener('playing', () => { status.textContent = ''; });
        if (player.error) showError();
    }

    const copyButton = document.getElementById('copy-summary');
    if (!copyButton) return;

    const summary = document.getElementById('summary-text');
    const status = document.getElementById('copy-status');
    copyButton.hidden = false;
    copyButton.addEventListener('click', async () => {
        status.textContent = '';
        try {
            await navigator.clipboard.writeText(summary.textContent);
            status.textContent = 'Summary copied.';
        } catch {
            const selection = window.getSelection();
            if (selection) {
                selection.selectAllChildren(summary);
            }
            status.textContent = selection && !selection.isCollapsed
                ? 'Summary selected. Use your device’s Copy command.'
                : 'Select the summary below and use your device’s Copy command.';
        }
    });
})();
