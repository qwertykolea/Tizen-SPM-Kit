// Drag & Drop Handling (Files & Recursive Folders) + Keyboard Activation
const folderInput = document.getElementById('folder-input');
const btnBrowseFolder = document.getElementById('btn-browse-folder');
const btnCancelRemote = document.getElementById('btn-cancel-remote');

function isRelevantDecryptFile(name) {
    const n = (name || '').toLowerCase();
    return n.endsWith('.tmg') || n.endsWith('.spm') || n.endsWith('.license') || n.endsWith('.zip') || n.endsWith('.wgt');
}

function readAllDirectoryEntries(dirReader) {
    return new Promise((resolve) => {
        const all = [];
        function nextBatch() {
            dirReader.readEntries((entries) => {
                if (!entries || entries.length === 0) {
                    resolve(all);
                } else {
                    all.push(...entries);
                    nextBatch();
                }
            }, () => resolve(all));
        }
        nextBatch();
    });
}

async function traverseFileSystemEntry(entry, prefix, results, state) {
    if (!entry || state.depth > 12 || results.length >= 2000) return;
    if (entry.isFile) {
        await new Promise((resolve) => {
            entry.file((file) => {
                file._relPath = prefix ? (prefix + '/' + file.name) : file.name;
                results.push(file);
                resolve();
            }, () => resolve());
        });
    } else if (entry.isDirectory) {
        state.hasDirectory = true;
        const nextPrefix = prefix ? (prefix + '/' + entry.name) : entry.name;
        const children = await readAllDirectoryEntries(entry.createReader());
        for (const child of children) {
            if (results.length >= 2000) break;
            await traverseFileSystemEntry(child, nextPrefix, results, { depth: state.depth + 1, hasDirectory: true });
        }
    }
}

async function extractDroppedFiles(dataTransfer, options) {
    const filterDecrypt = !options || options.filterDecryptFiles !== false;
    const items = dataTransfer && dataTransfer.items;
    if (items && items.length > 0 && typeof items[0].webkitGetAsEntry === 'function') {
        const entries = [];
        for (let i = 0; i < items.length; i++) {
            const entry = items[i].webkitGetAsEntry();
            if (entry) entries.push(entry);
        }
        if (entries.length > 0) {
            const collected = [];
            const state = { depth: 0, hasDirectory: false };
            for (const entry of entries) {
                await traverseFileSystemEntry(entry, '', collected, state);
            }
            if (filterDecrypt && state.hasDirectory) {
                const relevant = collected.filter(f => isRelevantDecryptFile(f.name));
                if (relevant.length > 0) {
                    logToTerminal(`[Web] Loaded ${relevant.length} package/license file(s) from dropped folder (skipped ${collected.length - relevant.length} other files).`);
                    return relevant;
                }
            }
            return collected;
        }
    }
    return Array.from((dataTransfer && dataTransfer.files) || []);
}

dropzone.addEventListener('click', () => fileInput.click());
dropzone.addEventListener('keydown', (e) => {
    if (e.key === 'Enter' || e.key === ' ') {
        e.preventDefault();
        fileInput.click();
    }
});
if (btnBrowseFolder && folderInput) {
    btnBrowseFolder.addEventListener('click', () => folderInput.click());
    folderInput.addEventListener('change', (e) => {
        const all = Array.from(e.target.files || []);
        all.forEach(f => { if (f.webkitRelativePath) f._relPath = f.webkitRelativePath; });
        const relevant = all.filter(f => isRelevantDecryptFile(f.name));
        if (relevant.length > 0) {
            logToTerminal(`[Web] Loaded ${relevant.length} package/license file(s) from folder (skipped ${all.length - relevant.length} other files).`);
            addSelectedFiles(relevant);
        } else {
            addSelectedFiles(all);
        }
        folderInput.value = '';
    });
}
['dragenter', 'dragover'].forEach(eventName => {
    dropzone.addEventListener(eventName, (e) => {
        e.preventDefault();
        dropzone.classList.add('dragover');
    });
});
['dragleave', 'drop'].forEach(eventName => {
    dropzone.addEventListener(eventName, (e) => {
        e.preventDefault();
        dropzone.classList.remove('dragover');
    });
});
dropzone.addEventListener('drop', async (e) => {
    const files = await extractDroppedFiles(e.dataTransfer);
    addSelectedFiles(files);
});
fileInput.addEventListener('change', (e) => {
    addSelectedFiles(e.target.files);
    fileInput.value = '';
});

function addSelectedFiles(fileList) {
    for (let f of fileList) {
        const key = f._relPath || f.name;
        if (!selectedFiles.some(existing => (existing._relPath || existing.name) === key && existing.size === f.size)) {
            selectedFiles.push(f);
            if (f.name.toLowerCase().endsWith('.tmg') && f.slice) {
                f.slice(0, 4).arrayBuffer().then(buf => {
                    const b = new Uint8Array(buf);
                    const isZip = b[0] === 0x50 && b[1] === 0x4B;
                    const isSqfs = (b[0] === 0x68 && b[1] === 0x73 && b[2] === 0x71 && b[3] === 0x73) ||
                                   (b[0] === 0x73 && b[1] === 0x71 && b[2] === 0x73 && b[3] === 0x68);
                    if (isZip || isSqfs) {
                        f._isContainer = true;
                        renderSelectedFiles();
                    }
                }).catch(() => {});
            }
        }
    }
    renderSelectedFiles();
}

window.removeFile = function(index) {
    selectedFiles.splice(index, 1);
    renderSelectedFiles();
};

btnClearFiles.addEventListener('click', () => {
    selectedFiles = [];
    fileInput.value = '';
    renderSelectedFiles();
});

function renderSelectedFiles() {
    selectedFilesList.innerHTML = '';
    if (selectedFiles.length === 0) {
        validationBanner.className = 'validation-banner';
        validationBanner.style.display = 'none';
        btnRemoteDecrypt.disabled = true;
        btnClearFiles.style.display = 'none';
        if (btnInspectUpload) btnInspectUpload.style.display = 'none';
        return;
    }

    btnClearFiles.style.display = 'inline-block';

    let archCount = 0;
    let pkgCount = 0;
    let licCount = 0;

    selectedFiles.forEach((file, idx) => {
        const name = file.name.toLowerCase();
        let badgeType = 'badge-err';
        let typeLabel = 'Unsupported';

        if (name.endsWith('.zip') || name.endsWith('.wgt') || file._isContainer) {
            badgeType = 'badge-archive';
            typeLabel = 'Archive';
            archCount++;
        } else if (name.endsWith('.spm') || name.endsWith('.tmg')) {
            badgeType = 'badge-package';
            typeLabel = 'Package';
            pkgCount++;
        } else if (name.endsWith('.license')) {
            badgeType = 'badge-license';
            typeLabel = 'License';
            licCount++;
        }

        const displayName = file._relPath || file.name;
        const div = document.createElement('div');
        div.className = 'file-item';
        div.innerHTML = `
            <div class="file-item-info">
                <span class="badge ${badgeType}">${typeLabel}</span>
                <strong>${escapeHtml(displayName)}</strong>
                <span style="color: var(--text-muted); font-size: 11px;">(${(file.size / 1024).toFixed(1)} KB)</span>
            </div>
            <button type="button" class="btn-remove" title="Remove">✕</button>
        `;
        const rmBtn = div.querySelector('.btn-remove');
        if (rmBtn) rmBtn.addEventListener('click', () => removeFile(idx));
        selectedFilesList.appendChild(div);
    });

    let ready = false;
    let message = '';

    if (archCount > 0) {
        ready = true;
        message = licCount > 0
            ? `✓ Ready to decrypt: ${archCount} archive(s) + ${licCount} external license(s).`
            : `✓ Ready to decrypt: ${archCount} archive(s) loaded.`;
        validationBanner.className = 'validation-banner ready';
    } else if (pkgCount > 0 && licCount > 0) {
        ready = true;
        message = `✓ Ready to decrypt: ${pkgCount} package(s) and ${licCount} license(s) ready!`;
        validationBanner.className = 'validation-banner ready';
    } else if (pkgCount > 0 && licCount === 0) {
        ready = false;
        message = '⚠️ Add widget.license to proceed.';
        validationBanner.className = 'validation-banner warn';
    } else if (pkgCount === 0 && licCount > 0) {
        ready = false;
        message = '⚠️ Add your package file (.tmg or .spm).';
        validationBanner.className = 'validation-banner warn';
    } else {
        ready = false;
        message = '⚠️ Please select .tmg, .spm, .license, or .zip.';
        validationBanner.className = 'validation-banner warn';
    }

    validationBanner.textContent = message;
    btnRemoteDecrypt.disabled = !ready;
    if (btnInspectUpload) {
        const hasArchiveUpload = selectedFiles.some(f => {
            const n = f.name.toLowerCase();
            return n.endsWith('.zip') || n.endsWith('.wgt') || !!f._isContainer;
        });
        btnInspectUpload.style.display = hasArchiveUpload ? 'inline-block' : 'none';
    }
}

const inspectModal = document.getElementById('inspect-modal');
const btnCloseInspect = document.getElementById('btn-close-inspect');
if (btnCloseInspect && inspectModal) {
    btnCloseInspect.addEventListener('click', () => { inspectModal.style.display = 'none'; });
    inspectModal.addEventListener('click', (e) => { if (e.target === inspectModal) inspectModal.style.display = 'none'; });
    document.addEventListener('keydown', (e) => {
        if (e.key === 'Escape' && inspectModal.style.display !== 'none') {
            inspectModal.style.display = 'none';
        }
    });
}

let currentInspectData = null;

function renderInspectEntries(filterQuery) {
    const tbody = document.getElementById('inspect-entries-tbody');
    if (!tbody || !currentInspectData) return;
    const allEntries = Array.isArray(currentInspectData.entries) ? currentInspectData.entries : [];
    const q = (filterQuery || '').toLowerCase().trim();
    const filtered = q ? allEntries.filter(e => (e.fullName || '').toLowerCase().includes(q)) : allEntries;

    if (filtered.length === 0) {
        tbody.innerHTML = '<tr><td colspan="3" style="text-align:center;color:var(--text-muted);">No matching entries</td></tr>';
        return;
    }

    const shown = filtered.slice(0, 500);
    let rowsHtml = shown.map(e => `
            <tr>
                <td style="font-family:monospace;font-size:11px;word-break:break-all;">${e.isDirectory ? '📁 ' : ''}${escapeHtml(e.fullName)}</td>
                <td style="white-space:nowrap;">${e.isDirectory ? '—' : formatSizeBytes(e.length)}</td>
                <td style="white-space:nowrap;">${e.isDirectory ? '—' : formatSizeBytes(e.compressedLength)}</td>
            </tr>
        `).join('');
    if (filtered.length > shown.length) {
        rowsHtml += `<tr><td colspan="3" style="text-align:center;color:var(--text-muted);font-size:11px;padding:8px;">Showing first ${shown.length} of ${filtered.length} entries</td></tr>`;
    }
    tbody.innerHTML = rowsHtml;
}

const inspectSearchInput = document.getElementById('inspect-search-input');
if (inspectSearchInput) {
    inspectSearchInput.addEventListener('input', () => renderInspectEntries(inspectSearchInput.value));
}

function showInspectModalData(data) {
    if (!inspectModal) return;
    currentInspectData = data;
    document.getElementById('inspect-modal-title').textContent = '🔍 ' + (data.fileName || 'Archive Preview');
    document.getElementById('inspect-modal-meta').textContent =
        `${data.totalEntries || 0} entries • ${formatSizeBytes(data.totalUncompressedBytes || 0)} uncompressed`;

    const manifestWrap = document.getElementById('inspect-manifest-wrap');
    const manifestPre = document.getElementById('inspect-manifest-pre');
    if (data.manifestXml) {
        manifestPre.textContent = data.manifestXml;
        manifestWrap.style.display = 'block';
    } else {
        manifestWrap.style.display = 'none';
    }

    if (inspectSearchInput) inspectSearchInput.value = '';
    renderInspectEntries('');
    inspectModal.style.display = 'flex';
}

async function inspectTvArchive(filePath) {
    try {
        const res = await fetch('/api/inspect?path=' + encodeURIComponent(filePath));
        const raw = await res.text();
        let data = {};
        try { data = JSON.parse(raw); } catch { data = { error: raw }; }
        if (!res.ok || data.error) throw new Error(data.error || ('HTTP ' + res.status));
        showInspectModalData(data);
    } catch (err) {
        logToTerminal(`[Inspect Error] ${err.message}`);
    }
}

if (btnInspectUpload) {
    btnInspectUpload.addEventListener('click', async () => {
        const archFile = selectedFiles.find(f => {
            const n = f.name.toLowerCase();
            return n.endsWith('.zip') || n.endsWith('.wgt') || !!f._isContainer;
        });
        if (!archFile) return;
        btnInspectUpload.disabled = true;
        try {
            const fd = new FormData();
            fd.append('file', archFile);
            const res = await fetch('/api/inspect', { method: 'POST', body: fd });
            const raw = await res.text();
            let data = {};
            try { data = JSON.parse(raw); } catch { data = { error: raw }; }
            if (!res.ok || data.error) throw new Error(data.error || ('HTTP ' + res.status));
            showInspectModalData(data);
        } catch (err) {
            logToTerminal(`[Inspect Error] ${err.message}`);
        } finally {
            btnInspectUpload.disabled = false;
        }
    });
}


    function setupFormatSwitch(btnId, initialFmt, onChange) {
        const btn = document.getElementById(btnId);
        if (!btn) return;
        btn.querySelectorAll('.fmt-opt').forEach(el => {
            el.classList.toggle('active', el.dataset.fmt === initialFmt);
        });
        btn.addEventListener('click', (e) => {
            const clickedOpt = e.target.closest('.fmt-opt');
            const cur = btn.querySelector('.fmt-opt.active')?.dataset?.fmt || 'zip';
            const next = clickedOpt ? clickedOpt.dataset.fmt : (cur === 'zip' ? 'wgt' : 'zip');
            btn.querySelectorAll('.fmt-opt').forEach(el => {
                el.classList.toggle('active', el.dataset.fmt === next);
            });
            onChange(next);
        });
    }

    setupFormatSwitch('btn-remote-format', remoteFormat, fmt => {
        remoteFormat = fmt;
        try { localStorage.setItem('spm_remote_fmt', fmt); } catch {}
    });
    setupFormatSwitch('btn-tv-format', tvDriveFormat, fmt => {
        tvDriveFormat = fmt;
        try { localStorage.setItem('spm_tv_fmt', fmt); } catch {}
    });

let isRemoteDecryptActive = false;
let remoteXhr = null;


if (btnCancelRemote) {
    btnCancelRemote.addEventListener('click', async () => {
        btnCancelRemote.disabled = true;
        btnCancelRemote.textContent = 'Cancelling...';
        await requestServerCancel();
        if (remoteXhr) {
            try { remoteXhr.abort(); } catch {}
        }
    });
}

// Remote Decrypt Upload & Stream Download (XHR for real upload/download progress)
btnRemoteDecrypt.addEventListener('click', async () => {
    isRemoteDecryptActive = true;
    btnRemoteDecrypt.disabled = true;
    if (btnCancelRemote) {
        btnCancelRemote.style.display = 'inline-block';
        btnCancelRemote.disabled = false;
        btnCancelRemote.textContent = '✕ Cancel';
    }
    progressContainer.style.display = 'block';
    progressFill.style.background = '';
    progressFill.style.width = '2%';
    progressMsg.textContent = 'Uploading to Samsung Smart TV...';

    const formData = new FormData();
    const format = remoteFormat || 'zip';
    formData.append('format', format);
    let downloadName = 'decrypted.' + format;

    let pkgDownloadCount = 0;
    const relPaths = [];
    selectedFiles.forEach(f => {
        formData.append('files', f);
        relPaths.push(f._relPath || f.webkitRelativePath || f.name);
        const n = f.name.toLowerCase();
        if (n.endsWith('.tmg') || n.endsWith('.spm') || n.endsWith('.zip') || n.endsWith('.wgt')) {
            pkgDownloadCount++;
            downloadName = pkgDownloadCount === 1
                ? (f.name.replace(/\.[^/.]+$/, '') + '.' + format)
                : ('decrypted.' + (pkgDownloadCount > 1 && format === 'wgt' ? 'zip' : format));
        }
    });
    formData.append('paths', JSON.stringify(relPaths));

    try {
        const result = await new Promise((resolve, reject) => {
            const xhr = new XMLHttpRequest();
            remoteXhr = xhr;
            xhr.open('POST', '/api/remote-decrypt?format=' + encodeURIComponent(format), true);
            xhr.responseType = 'blob';

            xhr.upload.onprogress = (ev) => {
                if (ev.lengthComputable && ev.total > 0) {
                    const pct = Math.min(30, Math.max(2, Math.round((ev.loaded / ev.total) * 30)));
                    progressFill.style.width = pct + '%';
                    progressMsg.textContent = `Uploading to TV... ${Math.round((ev.loaded / ev.total) * 100)}%`;
                }
            };
            xhr.upload.onload = () => {
                progressFill.style.width = '30%';
                progressMsg.textContent = 'Decrypting via TV hardware engine...';
            };
            xhr.onprogress = (ev) => {
                if (ev.lengthComputable && ev.total > 0) {
                    const pct = 85 + Math.min(14, Math.round((ev.loaded / ev.total) * 15));
                    progressFill.style.width = pct + '%';
                    progressMsg.textContent = `Downloading clean package... ${Math.round((ev.loaded / ev.total) * 100)}%`;
                }
            };
            xhr.onload = async () => {
                if (xhr.status >= 200 && xhr.status < 300) {
                    resolve({ blob: xhr.response, disp: xhr.getResponseHeader('Content-Disposition') || '' });
                    return;
                }
                let errText = '';
                try { errText = xhr.response ? await xhr.response.text() : ''; } catch {}
                if (xhr.status === 409) {
                    reject(new Error('Cancelled by user'));
                } else {
                    reject(new Error(errText || ('Decryption failed on TV (HTTP ' + xhr.status + ')')));
                }
            };
            xhr.onerror = () => reject(new Error('Network error communicating with TV'));
            xhr.onabort = () => {
                const abortErr = new Error('Cancelled by user');
                abortErr.name = 'AbortError';
                reject(abortErr);
            };
            xhr.send(formData);
        });

        if (result.disp && result.disp.includes('filename=')) {
            const match = result.disp.match(/filename=['"]?([^'";]+)/);
            if (match && match[1]) {
                downloadName = match[1];
            }
        }

        const blob = result.blob;
        const url = window.URL.createObjectURL(blob);
        const a = document.createElement('a');
        a.href = url;
        a.download = downloadName;
        document.body.appendChild(a);
        a.click();
        a.remove();
        setTimeout(() => window.URL.revokeObjectURL(url), 10000);

        progressFill.style.width = '100%';
        progressMsg.textContent = `✓ Decrypted ${downloadName} (${(blob.size / 1024 / 1024).toFixed(2)} MB)`;
        logToTerminal(`[Web] Successfully decrypted and downloaded ${downloadName} (${blob.size} bytes)`);
    } catch (err) {
        const cancelled = err.name === 'AbortError' || /cancelled/i.test(err.message || '');
        progressFill.style.width = '100%';
        progressFill.style.background = cancelled ? 'var(--warning)' : 'var(--error)';
        progressMsg.textContent = cancelled ? 'Cancelled by user.' : ('Error: ' + err.message);
        logToTerminal(cancelled ? '[Cancelled] Remote decryption cancelled by user.' : `[Web Error] ${err.message}`);
    } finally {
        isRemoteDecryptActive = false;
        remoteXhr = null;
        if (btnCancelRemote) {
            btnCancelRemote.style.display = 'none';
            btnCancelRemote.disabled = false;
            btnCancelRemote.textContent = '✕ Cancel';
        }
        renderSelectedFiles();
        if (isHistoryVisible) loadHistory();
    }
});

