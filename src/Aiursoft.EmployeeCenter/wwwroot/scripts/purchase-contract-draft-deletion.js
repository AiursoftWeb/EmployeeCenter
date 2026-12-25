'use strict';

(function () {
    function initialize(document, location) {
        const modal = document.getElementById('delete-contract-draft-modal');
        if (!modal) return;
        const form = document.getElementById('delete-contract-draft-form');
        const number = document.getElementById('delete-contract-draft-number');
        const name = document.getElementById('delete-contract-draft-name');
        const id = document.getElementById('delete-contract-draft-id');
        const version = document.getElementById('delete-contract-draft-version');
        const reason = document.getElementById('delete-contract-draft-reason');
        const confirm = document.getElementById('delete-contract-draft-confirm');
        let ready = false;

        function reset() {
            ready = false;
            form.reset();
            form.removeAttribute('action');
            number.textContent = '';
            name.textContent = '';
            id.value = '';
            version.value = '';
            reason.value = '';
            confirm.disabled = true;
        }

        modal.addEventListener('show.bs.modal', event => {
            reset();
            const data = event.relatedTarget?.dataset;
            if (!data?.deleteUrl || !data.contractId || !/^\d+$/.test(data.contractVersion || '')) {
                event.preventDefault();
                return;
            }
            let endpoint;
            try {
                endpoint = new URL(data.deleteUrl, location.href);
                if (endpoint.origin !== location.origin || !/^https?:$/.test(endpoint.protocol)) throw new Error('Invalid endpoint');
            } catch {
                event.preventDefault();
                return;
            }
            form.setAttribute('action', endpoint.href);
            id.value = data.contractId;
            version.value = data.contractVersion;
            number.textContent = data.contractNumber || '';
            name.textContent = data.contractName || '';
            ready = true;
            confirm.disabled = false;
        });
        modal.addEventListener('shown.bs.modal', () => {
            if (ready) reason.focus();
        });
        modal.addEventListener('hidden.bs.modal', reset);
        form.addEventListener('submit', event => {
            if (!ready || !reason.value.trim()) {
                event.preventDefault();
                reason.focus();
            }
        });
    }

    if (typeof module !== 'undefined' && module.exports) module.exports = { initialize };
    if (typeof document !== 'undefined') initialize(document, window.location);
})();
