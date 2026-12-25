(() => {
    function initialize() {
        document.querySelectorAll('[data-multiple-evidence-upload]').forEach(form => {
        const fileInput = form.querySelector('input[type=file]');
        const category = form.querySelector('select[name=category]');
        const status = form.querySelector('[data-upload-status]');
        const retry = form.querySelector('[data-upload-retry]');
        const jobs = [];
        let busy = false;
        form.addEventListener('submit', event => event.preventDefault());
        async function uploadAndLink() {
            if (busy) return;
            busy = true;
            fileInput.disabled = category.disabled = retry.disabled = true;
            try {
                for (const job of jobs.filter(item => !item.done)) {
                    job.row.textContent = `${job.file.name} — ${job.path ? '正在关联…' : '正在上传…'}`;
                    try {
                        if (!job.path) {
                            const body = new FormData();
                            body.append('file', job.file);
                            const response = await fetch(form.dataset.uploadUrl, { method: 'POST', body });
                            if (!response.ok) throw new Error(await response.text());
                            const result = await response.json();
                            if (typeof result.Path !== 'string' || !result.Path.trim() || result.Path === 'invalidPath')
                                throw new Error('上传未返回有效文件路径');
                            job.path = result.Path;
                        }
                        const body = new FormData(form);
                        body.set('storagePath', job.path);
                        body.set('category', job.category);
                        const response = await fetch(form.action, { method: 'POST', body });
                        if (!response.ok || !response.redirected || new URL(response.url).pathname !== new URL(window.location.href).pathname)
                            throw new Error('关联失败，请重试或刷新检查权限及合同状态');
                        const page = new DOMParser().parseFromString(await response.text(), 'text/html');
                        const attachments = page.getElementById(form.dataset.attachmentList);
                        if (!attachments) throw new Error('无法确认关联结果，请刷新检查');
                        document.getElementById(form.dataset.attachmentList).replaceWith(attachments);
                        const version = page.querySelector('input[name="version"]');
                        if (version) document.querySelectorAll('input[name="version"]').forEach(input => input.value = version.value);
                        job.done = true;
                        job.row.textContent = `${job.file.name} — 上传成功，已关联`;
                    } catch (error) {
                        job.row.textContent = `${job.file.name} — ${job.path ? '已上传，关联失败' : '上传失败'}：${error.message}`;
                    }
                }
            } finally {
                busy = false;
                fileInput.value = '';
                fileInput.disabled = category.disabled = retry.disabled = false;
                retry.hidden = !jobs.some(job => !job.done);
            }
        }
        fileInput.addEventListener('change', () => {
            if (busy) return;
            for (const file of fileInput.files) {
                const row = document.createElement('div');
                status.append(row);
                jobs.push({ file, category: category.value, row, path: null, done: false });
            }
            uploadAndLink();
        });
        retry.addEventListener('click', uploadAndLink);
        });
    }
    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', initialize, { once: true });
    else initialize();
})();
