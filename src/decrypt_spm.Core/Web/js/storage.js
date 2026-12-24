// TV Storages
chkShowInternal.addEventListener('change', () => {
    try { localStorage.setItem('spm_show_internal', chkShowInternal.checked ? '1' : '0'); } catch {}
    renderStoragesTable();
});

async function loadStorages() {
    try {
        storagesTbody.innerHTML = '<tr><td colspan="4" style="text-align:center;">Scanning TV drives...</td></tr>';
        const res = await fetch('/api/storages');
        if (!res.ok) throw new Error('HTTP ' + res.status);
        rawStorages = await res.json();
        renderStoragesTable();
    } catch (e) {
        storagesTbody.innerHTML = `<tr><td colspan="4" style="color:var(--error);">Failed to load storages: ${escapeHtml(e.message)}</td></tr>`;
    }
}

function renderStoragesTable() {
    storagesTbody.innerHTML = '';
    const showInternal = chkShowInternal.checked;
    const filtered = showInternal 
        ? rawStorages 
        : rawStorages.filter(s => s.deviceType === 1);

    if (filtered.length === 0) {
        storagesTbody.innerHTML = `<tr><td colspan="4" style="text-align:center; color: var(--text-muted);">
            ${showInternal ? 'No storage drives found' : 'No USB flash drives detected (Check "Show Internal" to see TV partitions)'}
        </td></tr>`;
        return;
    }

    filtered.forEach(s => {
        const tr = document.createElement('tr');
        const badgeClass = s.deviceType === 1 ? 'badge-usb' : '';
        const typeText = s.deviceType === 1 ? 'USB Flash' : 'Internal';
        const freeMb = (s.availableSizeBytes / 1024 / 1024).toFixed(0);
        const totalMb = (s.totalSizeBytes / 1024 / 1024).toFixed(0);

        const uploadBtnHtml = s.deviceType === 1
            ? ` <button type="button" class="btn-secondary btn-upload-drive" data-root="${escapeHtml(s.rootPath)}" data-name="${escapeHtml(s.displayName)}" style="padding: 3px 8px; font-size: 11px;">⬆ Upload</button>`
            : '';

        tr.innerHTML = `
            <td><strong>${escapeHtml(s.displayName)}</strong></td>
            <td><span class="badge ${badgeClass}">${typeText}</span></td>
            <td>${freeMb} MB free / ${totalMb} MB</td>
            <td><button type="button" class="btn-secondary btn-scan-drive" data-root="${escapeHtml(s.rootPath)}" style="padding: 3px 8px; font-size: 11px;">Scan</button>${uploadBtnHtml}</td>
        `;
        storagesTbody.appendChild(tr);
    });
}

storagesTbody.addEventListener('click', (e) => {
    const uploadBtn = e.target.closest('.btn-upload-drive');
    if (uploadBtn) {
        const root = uploadBtn.getAttribute('data-root');
        const name = uploadBtn.getAttribute('data-name') || root;
        if (root) openUploadUsbModal(root, name);
        return;
    }
    const btn = e.target.closest('.btn-scan-drive');
    if (!btn) return;
    const root = btn.getAttribute('data-root');
    if (root) scanStorage(encodeURIComponent(root));
});

let scanGeneration = 0;
let selectedStorageIsUsb = false;
let isTvDecryptActive = false;

window.scanStorage = async function(encodedPath) {
    const myGen = ++scanGeneration;
    selectedStoragePath = decodeURIComponent(encodedPath);
    const matchedDrive = rawStorages.find(s => s.rootPath === selectedStoragePath);
    selectedStorageIsUsb = !!(matchedDrive && matchedDrive.deviceType === 1);
    if (btnOpenUploadUsb) {
        btnOpenUploadUsb.style.display = selectedStorageIsUsb ? 'inline-block' : 'none';
    }
    chkAll.checked = false;
    otherFilesTruncated = false;
    packagesTbody.innerHTML = '<tr><td colspan="6" style="text-align:center;">Scanning drive...</td></tr>';
    try {
        const res = await fetch('/api/scan?path=' + encodedPath + (showAllFiles ? '&all=1' : ''));
        if (myGen !== scanGeneration) return;
        if (!res.ok) {
            const txt = await res.text();
            throw new Error(txt || 'Scan failed');
        }
        const data = await res.json();
        if (myGen !== scanGeneration) return;
        const pkgs = (data.packages || []).map(p => ({ ...p, isArchive: false, isOtherFile: false }));
        const archs = (data.archives || []).map(a => ({ ...a, isArchive: true, isOtherFile: false, matchedLicense: null, isSelected: false }));
        const others = (data.otherFiles || []).map(o => ({ ...o, isArchive: false, isOtherFile: true, matchedLicense: null, isSelected: false }));
        otherFilesTruncated = !!data.otherFilesTruncated;
        scannedPackages = [...pkgs, ...archs, ...others];
        renderPackagesTable();
    } catch (e) {
        if (myGen !== scanGeneration) return;
        scannedPackages = [];
        otherFilesTruncated = false;
        btnDecryptTv.disabled = true;
        packagesTbody.innerHTML = `<tr><td colspan="6" style="color:var(--error);">Scan error: ${escapeHtml(e.message)}</td></tr>`;
    }
};

if (chkShowAllFiles) {
    chkShowAllFiles.addEventListener('change', () => {
        showAllFiles = chkShowAllFiles.checked;
        if (selectedStoragePath) {
            scanStorage(encodeURIComponent(selectedStoragePath));
        }
    });
}
if (tvFilesFilter) {
    tvFilesFilter.addEventListener('input', () => {
        tvFilesFilterQuery = (tvFilesFilter.value || '').trim().toLowerCase();
        renderPackagesTable();
    });
}
if (btnOpenUploadUsb) {
    btnOpenUploadUsb.addEventListener('click', () => {
        if (!selectedStoragePath || !selectedStorageIsUsb) return;
        const matched = rawStorages.find(s => s.rootPath === selectedStoragePath);
        openUploadUsbModal(selectedStoragePath, matched ? matched.displayName : selectedStoragePath);
    });
}

function updateDecryptTvButtonState() {
    const hasChecked = scannedPackages.some(p => !p.isOtherFile && p.isSelected);
    btnDecryptTv.disabled = isTvDecryptActive || !hasChecked;
}

function renderTvOutputsBanner(outputFiles) {
    if (!tvOutputsBanner) return;
    if (!Array.isArray(outputFiles) || outputFiles.length === 0) {
        tvOutputsBanner.style.display = 'none';
        tvOutputsBanner.innerHTML = '';
        return;
    }
    tvOutputsBanner.innerHTML = '';
    const lbl = document.createElement('span');
    lbl.textContent = '✓ Ready to download to PC:';
    lbl.style.fontWeight = '600';
    tvOutputsBanner.appendChild(lbl);

    outputFiles.forEach(item => {
        const a = document.createElement('a');
        a.className = 'output-download-chip';
        a.href = '/api/storage/download?path=' + encodeURIComponent(item.filePath);
        a.download = item.fileName || 'decrypted.zip';
        a.textContent = `⬇ ${item.fileName} (${formatSizeBytes(item.sizeBytes)})`;
        tvOutputsBanner.appendChild(a);
    });
    tvOutputsBanner.style.display = 'flex';
}

if (btnCancelTv) {
    btnCancelTv.addEventListener('click', async () => {
        btnCancelTv.disabled = true;
        btnCancelTv.textContent = 'Cancelling...';
        await requestServerCancel();
    });
}

chkAll.addEventListener('change', () => {
    const isChecked = chkAll.checked;
    document.querySelectorAll('.pkg-chk').forEach(c => {
        c.checked = isChecked;
        const idx = parseInt(c.getAttribute('data-index'));
        if (scannedPackages[idx]) {
            scannedPackages[idx].isSelected = isChecked;
        }
    });
    updateDecryptTvButtonState();
});

document.addEventListener('change', (e) => {
    if (e.target && e.target.classList.contains('pkg-chk')) {
        const idx = parseInt(e.target.getAttribute('data-index'));
        if (scannedPackages[idx]) {
            scannedPackages[idx].isSelected = e.target.checked;
        }
        updateDecryptTvButtonState();
    }
});

btnDecryptTv.addEventListener('click', async () => {
    const selected = scannedPackages.filter(p => p.isSelected);
    if (selected.length === 0) {
        alert('Please select at least one package or archive to decrypt.');
        return;
    }

    isTvDecryptActive = true;
    btnDecryptTv.disabled = true;
    btnDecryptTv.textContent = 'Decrypting on TV...';
    if (btnCancelTv) {
        btnCancelTv.style.display = 'inline-block';
        btnCancelTv.disabled = false;
        btnCancelTv.textContent = '✕ Cancel';
    }
    renderTvOutputsBanner([]);

    try {
        const paths = selected.map(p => p.filePath);
        const res = await fetch('/api/decrypt-tv', {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ paths: paths, format: tvDriveFormat })
        });

        if (!res.ok) {
            const txt = await res.text();
            throw new Error(txt || 'Decryption on TV failed');
        }

        const data = await res.json();
        if (Array.isArray(data.outputFiles) && data.outputFiles.length > 0) {
            renderTvOutputsBanner(data.outputFiles);
        }
        if (data.cancelled) {
            logToTerminal(`[Cancelled] TV decryption cancelled (${data.decryptedCount || 0}/${data.totalRequested || paths.length} completed).`);
            if (selectedStoragePath) {
                await scanStorage(encodeURIComponent(selectedStoragePath));
            }
        } else if (data.success) {
            logToTerminal(`[Web] Successfully decrypted ${data.decryptedCount} of ${data.totalRequested} package(s) on TV drive.`);
            if (data.errors && data.errors.length > 0) {
                logToTerminal(`[Web Warning] Partial errors: ${data.errors.join('; ')}`);
            }
            if (selectedStoragePath) {
                await scanStorage(encodeURIComponent(selectedStoragePath));
            }
        } else {
            const errMsg = (data.errors && data.errors.length > 0) ? data.errors.join('; ') : 'Unknown error';
            logToTerminal(`[Web Error] TV Decryption failed: ${errMsg}`);
        }
    } catch (err) {
        logToTerminal(`[Web Error] ${err.message}`);
    } finally {
        isTvDecryptActive = false;
        btnDecryptTv.textContent = 'Decrypt Selected';
        if (btnCancelTv) {
            btnCancelTv.style.display = 'none';
            btnCancelTv.disabled = false;
            btnCancelTv.textContent = '✕ Cancel';
        }
        updateDecryptTvButtonState();
        if (isHistoryVisible) loadHistory();
    }
});

// USB File Delete Modal
const deleteModal = document.getElementById('delete-modal');
const deleteModalName = document.getElementById('delete-modal-name');
const deleteModalPath = document.getElementById('delete-modal-path');
const btnCloseDelete = document.getElementById('btn-close-delete');
const btnCancelDelete = document.getElementById('btn-cancel-delete');
const btnConfirmDelete = document.getElementById('btn-confirm-delete');
let pendingDeletePath = '';

function closeDeleteModal() {
    pendingDeletePath = '';
    if (deleteModal) deleteModal.style.display = 'none';
}

function openDeleteModal(fileName, filePath) {
    if (!deleteModal) return;
    pendingDeletePath = filePath;
    if (deleteModalName) deleteModalName.textContent = fileName;
    if (deleteModalPath) deleteModalPath.textContent = filePath;
    if (btnConfirmDelete) {
        btnConfirmDelete.disabled = false;
        btnConfirmDelete.textContent = '🗑 Delete Permanently';
    }
    deleteModal.style.display = 'flex';
}

if (btnCloseDelete) btnCloseDelete.addEventListener('click', closeDeleteModal);
if (btnCancelDelete) btnCancelDelete.addEventListener('click', closeDeleteModal);
if (deleteModal) {
    deleteModal.addEventListener('click', (e) => { if (e.target === deleteModal) closeDeleteModal(); });
    document.addEventListener('keydown', (e) => {
        if (e.key === 'Escape' && deleteModal.style.display !== 'none') closeDeleteModal();
    });
}
if (btnConfirmDelete) {
    btnConfirmDelete.addEventListener('click', async () => {
        if (!pendingDeletePath) return;
        const targetPath = pendingDeletePath;
        btnConfirmDelete.disabled = true;
        btnConfirmDelete.textContent = 'Deleting...';
        try {
            const res = await fetch('/api/storage/delete', {
                method: 'POST',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify({ path: targetPath })
            });
            const raw = await res.text();
            let data = {};
            try { data = JSON.parse(raw); } catch { data = { error: raw }; }
            if (!res.ok || data.error) throw new Error(data.error || ('HTTP ' + res.status));
            logToTerminal(`[Web] Deleted USB file: ${targetPath}`);
            closeDeleteModal();
            if (selectedStoragePath) {
                await scanStorage(encodeURIComponent(selectedStoragePath));
            }
        } catch (err) {
            logToTerminal(`[Web Error] Delete failed: ${err.message}`);
            closeDeleteModal();
        }
    });
}


function renderPackagesTable() {
    packagesTbody.innerHTML = '';
    if (scannedPackages.length === 0) {
        packagesTbody.innerHTML = '<tr><td colspan="6" style="text-align:center;">No packages or archives found on this drive</td></tr>';
        btnDecryptTv.disabled = true;
        return;
    }

    const q = tvFilesFilterQuery;
    let visibleCount = 0;

    scannedPackages.forEach((pkg, index) => {
        if (q) {
            const hayName = (pkg.fileName || '').toLowerCase();
            const hayPath = (pkg.filePath || '').toLowerCase();
            if (!hayName.includes(q) && !hayPath.includes(q)) return;
        }
        visibleCount++;

        const tr = document.createElement('tr');
        const sizeText = formatSizeBytes(pkg.sizeBytes);
        let licText = '<span style="color: var(--error);">Missing</span>';
        let statusBadge = '<span class="badge badge-ready">Ready</span>';
        let actionsHtml = '';

        if (pkg.isOtherFile) {
            const extLabel = (pkg.extension || '').replace(/^\./, '').toUpperCase() || 'FILE';
            licText = '<span style="color: var(--text-muted);">—</span>';
            statusBadge = `<span class="badge">${escapeHtml(extLabel)}</span>`;
        } else if (pkg.isArchive) {
            licText = '<span style="color: var(--text-muted);">—</span>';
            statusBadge = `<span class="badge badge-package">${escapeHtml((pkg.extension || 'ARCHIVE').toUpperCase())}</span>`;
            actionsHtml += `<button type="button" class="btn-secondary pkg-action-btn btn-inspect-tv" data-path="${escapeHtml(pkg.filePath)}" title="Preview archive contents">🔍</button>`;
        } else {
            if (pkg.matchedLicense) {
                const lic = pkg.matchedLicense;
                licText = `<div class="lic-cell"><span style="color: var(--success);">✓ ${escapeHtml(lic.fileName)}</span><a class="btn-secondary pkg-action-btn" href="/api/storage/download?path=${encodeURIComponent(lic.filePath)}" download="${escapeHtml(lic.fileName)}" title="Download license file to PC">⬇</a></div>`;
            }
            if (pkg.status === 1) statusBadge = '<span class="badge badge-package">DECRYPTING</span>';
            else if (pkg.status === 2) statusBadge = '<span class="badge badge-package">UNPACKING</span>';
            else if (pkg.status === 3) statusBadge = '<span class="badge badge-ready">DONE</span>';
            else if (pkg.status === 4) statusBadge = '<span class="badge badge-err">FAILED</span>';
            if (pkg.isArchiveContainer) {
                actionsHtml += `<button type="button" class="btn-secondary pkg-action-btn btn-inspect-tv" data-path="${escapeHtml(pkg.filePath)}" title="Preview archive contents">🔍</button>`;
            }
        }

        if (!pkg.isOtherFile) {
            actionsHtml += `<button type="button" class="btn-secondary pkg-action-btn btn-row-decrypt-dl" data-path="${escapeHtml(pkg.filePath)}" data-name="${escapeHtml(pkg.fileName)}" title="Decrypt on TV and download directly to PC (without writing to USB)">⚡⬇</button>`;
        }
        actionsHtml += `<a class="btn-secondary pkg-action-btn" href="/api/storage/download?path=${encodeURIComponent(pkg.filePath)}" download="${escapeHtml(pkg.fileName)}" title="Download file to PC">⬇</a>`;
        if (selectedStorageIsUsb) {
            actionsHtml += `<button type="button" class="btn-secondary btn-danger pkg-action-btn btn-delete-usb" data-name="${escapeHtml(pkg.fileName)}" data-path="${escapeHtml(pkg.filePath)}" title="Delete file from USB">🗑</button>`;
        }

        const checkboxHtml = pkg.isOtherFile
            ? '<span style="color:var(--text-muted); font-size:11px;">—</span>'
            : `<input type="checkbox" class="pkg-chk" data-index="${index}" ${pkg.isSelected ? 'checked' : ''}>`;

        tr.innerHTML = `
            <td>${checkboxHtml}</td>
            <td><strong>${escapeHtml(pkg.fileName)}</strong><div style="font-size:11px; color:var(--text-muted); font-family:monospace; word-break:break-all;">${escapeHtml(pkg.filePath)}</div></td>
            <td style="white-space:nowrap; font-variant-numeric:tabular-nums;">${sizeText}</td>
            <td>${licText}</td>
            <td>${statusBadge}</td>
            <td><div class="pkg-actions">${actionsHtml}</div></td>
        `;
        packagesTbody.appendChild(tr);
    });

    if (visibleCount === 0) {
        packagesTbody.innerHTML = '<tr><td colspan="6" style="text-align:center; color:var(--text-muted);">No matching files for current filter</td></tr>';
    } else if (otherFilesTruncated) {
        const infoTr = document.createElement('tr');
        infoTr.innerHTML = '<td colspan="6" style="text-align:center; font-size:11px; color:var(--warning);">Showing first 500 additional files. Use the filter box to narrow results or browse folders via Upload.</td>';
        packagesTbody.appendChild(infoTr);
    }

    updateDecryptTvButtonState();
}

// Interactive USB Upload Modal
const uploadUsbModal = document.getElementById('upload-usb-modal');
const uploadDriveSubtitle = document.getElementById('upload-usb-drive-subtitle');
const btnCloseUploadUsb = document.getElementById('btn-close-upload-usb');
const btnCancelUploadUsb = document.getElementById('btn-cancel-upload-usb');
const btnUploadDirUp = document.getElementById('btn-upload-dir-up');
const uploadBreadcrumbs = document.getElementById('upload-breadcrumbs');
const uploadFreeSpace = document.getElementById('upload-free-space');
const uploadDirList = document.getElementById('upload-dir-list');
const uploadNewFolderInput = document.getElementById('upload-new-folder-name');
const btnUploadCreateFolder = document.getElementById('btn-upload-create-folder');
const uploadUsbDropzone = document.getElementById('upload-usb-dropzone');
const uploadUsbFileInput = document.getElementById('upload-usb-file-input');
const uploadUsbFolderInput = document.getElementById('upload-usb-folder-input');
const btnUploadPickFiles = document.getElementById('btn-upload-pick-files');
const btnUploadPickFolder = document.getElementById('btn-upload-pick-folder');
const chkUploadOverwrite = document.getElementById('chk-upload-overwrite');
const uploadSelectedList = document.getElementById('upload-selected-list');
const uploadProgressWrap = document.getElementById('upload-progress-wrap');
const uploadProgressFill = document.getElementById('upload-progress-fill');
const uploadProgressMsg = document.getElementById('upload-progress-msg');
const btnUploadClear = document.getElementById('btn-upload-clear');
const btnConfirmUploadUsb = document.getElementById('btn-confirm-upload-usb');

let uploadDriveRoot = '';
let uploadCurrentDir = '';
let uploadParentDir = null;
let uploadQueueFiles = [];
let uploadInFlight = false;

function closeUploadUsbModal() {
    if (uploadInFlight) return;
    if (uploadUsbModal) uploadUsbModal.style.display = 'none';
}

function updateUploadFilesSummary() {
    if (!uploadSelectedList || !btnConfirmUploadUsb) return;
    if (uploadQueueFiles.length === 0) {
        uploadSelectedList.style.display = 'none';
        uploadSelectedList.innerHTML = '';
        if (btnUploadClear) btnUploadClear.style.display = 'none';
        btnConfirmUploadUsb.disabled = true;
        return;
    }

    let totalSize = 0;
    uploadQueueFiles.forEach(f => { totalSize += (f.size || 0); });
    const previewLimit = 8;

    uploadSelectedList.innerHTML = '';

    const summary = document.createElement('div');
    summary.style.fontWeight = '600';
    summary.style.color = 'var(--text)';
    summary.style.marginBottom = '4px';
    summary.textContent = `${uploadQueueFiles.length} file(s) • ${formatSizeBytes(totalSize)}`;
    uploadSelectedList.appendChild(summary);

    uploadQueueFiles.slice(0, previewLimit).forEach(f => {
        const rel = f._relPath || f.webkitRelativePath || f.name;
        const line = document.createElement('div');
        line.style.fontFamily = 'monospace';
        line.style.fontSize = '11px';
        line.style.whiteSpace = 'nowrap';
        line.style.overflow = 'hidden';
        line.style.textOverflow = 'ellipsis';
        line.textContent = `• ${rel} (${formatSizeBytes(f.size)})`;
        uploadSelectedList.appendChild(line);
    });

    if (uploadQueueFiles.length > previewLimit) {
        const more = document.createElement('div');
        more.style.fontSize = '11px';
        more.style.color = 'var(--accent)';
        more.textContent = `...and ${uploadQueueFiles.length - previewLimit} more file(s)`;
        uploadSelectedList.appendChild(more);
    }

    uploadSelectedList.style.display = 'block';
    if (btnUploadClear) btnUploadClear.style.display = 'inline-block';
    btnConfirmUploadUsb.disabled = uploadInFlight || !uploadCurrentDir;
}

function renderUploadBreadcrumbs(rootPath, currentPath) {
    if (!uploadBreadcrumbs) return;
    uploadBreadcrumbs.innerHTML = '';
    const normRoot = (rootPath || '').replace(/\/+$/, '');
    const normCur = (currentPath || '').replace(/\/+$/, '');

    const rootBtn = document.createElement('button');
    rootBtn.type = 'button';
    rootBtn.className = 'upload-crumb';
    rootBtn.textContent = normRoot.split('/').pop() || normRoot || '/';
    rootBtn.addEventListener('click', () => loadUploadDirectory(normRoot));
    uploadBreadcrumbs.appendChild(rootBtn);

    if (normCur.length > normRoot.length && normCur.startsWith(normRoot)) {
        const rel = normCur.substring(normRoot.length).replace(/^\/+/, '');
        const parts = rel ? rel.split('/') : [];
        let acc = normRoot;
        parts.forEach(part => {
            acc += '/' + part;
            const sep = document.createElement('span');
            sep.textContent = '/';
            sep.style.color = 'var(--text-muted)';
            uploadBreadcrumbs.appendChild(sep);

            const target = acc;
            const crumb = document.createElement('button');
            crumb.type = 'button';
            crumb.className = 'upload-crumb';
            crumb.textContent = part;
            crumb.addEventListener('click', () => loadUploadDirectory(target));
            uploadBreadcrumbs.appendChild(crumb);
        });
    }
}

async function loadUploadDirectory(dirPath) {
    if (!uploadDirList) return;
    uploadDirList.innerHTML = '<div style="padding:10px; font-size:12px; color:var(--text-muted);">Loading folders...</div>';
    try {
        const res = await fetch('/api/storage/dirs?path=' + encodeURIComponent(dirPath) + '&root=' + encodeURIComponent(uploadDriveRoot));
        const raw = await res.text();
        let data = {};
        try { data = JSON.parse(raw); } catch { data = { error: raw }; }
        if (!res.ok || data.error) throw new Error(data.error || ('HTTP ' + res.status));

        uploadCurrentDir = data.currentPath || dirPath;
        uploadParentDir = data.parentPath || null;
        if (btnUploadDirUp) btnUploadDirUp.disabled = !uploadParentDir;
        renderUploadBreadcrumbs(data.rootPath || uploadDriveRoot, uploadCurrentDir);

        if (uploadFreeSpace) {
            uploadFreeSpace.textContent = data.freeBytes >= 0
                ? `${formatSizeBytes(data.freeBytes)} free`
                : '';
        }

        const dirs = Array.isArray(data.directories) ? data.directories : [];
        uploadDirList.innerHTML = '';
        if (dirs.length === 0) {
            uploadDirList.innerHTML = '<div style="padding:10px; font-size:12px; color:var(--text-muted);">No subfolders here (files will upload to this folder)</div>';
        } else {
            dirs.forEach(d => {
                const btn = document.createElement('button');
                btn.type = 'button';
                btn.className = 'upload-dir-item';
                btn.innerHTML = `<span>📁 ${escapeHtml(d.name)}</span><span style="color:var(--text-muted); font-size:11px;">Open →</span>`;
                btn.addEventListener('click', () => loadUploadDirectory(d.path));
                uploadDirList.appendChild(btn);
            });
        }
        updateUploadFilesSummary();
    } catch (err) {
        uploadDirList.innerHTML = `<div style="padding:10px; font-size:12px; color:var(--error);">Failed to list folder: ${escapeHtml(err.message)}</div>`;
    }
}

window.openUploadUsbModal = function(driveRoot, driveName) {
    if (!uploadUsbModal || !driveRoot) return;
    uploadDriveRoot = driveRoot;
    uploadCurrentDir = driveRoot;
    uploadParentDir = null;
    uploadQueueFiles = [];
    if (uploadNewFolderInput) uploadNewFolderInput.value = '';
    if (uploadUsbFileInput) uploadUsbFileInput.value = '';
    if (uploadUsbFolderInput) uploadUsbFolderInput.value = '';
    if (uploadProgressWrap) uploadProgressWrap.style.display = 'none';
    if (uploadProgressFill) uploadProgressFill.style.width = '0%';
    if (uploadProgressMsg) uploadProgressMsg.textContent = '';
    if (uploadDriveSubtitle) uploadDriveSubtitle.textContent = `${driveName} (${driveRoot})`;
    updateUploadFilesSummary();
    uploadUsbModal.style.display = 'flex';
    loadUploadDirectory(driveRoot);
};

if (btnCloseUploadUsb) btnCloseUploadUsb.addEventListener('click', closeUploadUsbModal);
if (btnCancelUploadUsb) btnCancelUploadUsb.addEventListener('click', closeUploadUsbModal);
if (uploadUsbModal) {
    uploadUsbModal.addEventListener('click', (e) => { if (e.target === uploadUsbModal) closeUploadUsbModal(); });
    document.addEventListener('keydown', (e) => {
        if (e.key === 'Escape' && uploadUsbModal.style.display !== 'none') closeUploadUsbModal();
    });
}
if (btnUploadDirUp) {
    btnUploadDirUp.addEventListener('click', () => {
        if (uploadParentDir) loadUploadDirectory(uploadParentDir);
    });
}
if (btnUploadCreateFolder) {
    btnUploadCreateFolder.addEventListener('click', async () => {
        if (!uploadCurrentDir || !uploadNewFolderInput) return;
        const folderName = (uploadNewFolderInput.value || '').trim();
        if (!folderName) return;
        btnUploadCreateFolder.disabled = true;
        try {
            const res = await fetch('/api/storage/mkdir', {
                method: 'POST',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify({ parentPath: uploadCurrentDir, name: folderName })
            });
            const raw = await res.text();
            let data = {};
            try { data = JSON.parse(raw); } catch { data = { error: raw }; }
            if (!res.ok || data.error) throw new Error(data.error || ('HTTP ' + res.status));
            uploadNewFolderInput.value = '';
            logToTerminal(`[Web] Created USB folder: ${data.path}`);
            await loadUploadDirectory(data.path || uploadCurrentDir);
        } catch (err) {
            logToTerminal(`[Web Error] Create folder failed: ${err.message}`);
            if (uploadProgressMsg) uploadProgressMsg.textContent = 'Create folder failed: ' + err.message;
        } finally {
            btnUploadCreateFolder.disabled = false;
        }
    });
}
if (btnUploadPickFiles && uploadUsbFileInput) {
    btnUploadPickFiles.addEventListener('click', () => uploadUsbFileInput.click());
    uploadUsbFileInput.addEventListener('change', (e) => {
        const picked = Array.from(e.target.files || []);
        picked.forEach(f => { f._relPath = f.name; });
        uploadQueueFiles = picked;
        updateUploadFilesSummary();
    });
}
if (btnUploadPickFolder && uploadUsbFolderInput) {
    btnUploadPickFolder.addEventListener('click', () => uploadUsbFolderInput.click());
    uploadUsbFolderInput.addEventListener('change', (e) => {
        const picked = Array.from(e.target.files || []);
        picked.forEach(f => { f._relPath = f.webkitRelativePath || f.name; });
        uploadQueueFiles = picked;
        updateUploadFilesSummary();
    });
}
if (uploadUsbDropzone) {
    uploadUsbDropzone.addEventListener('click', () => { if (uploadUsbFileInput) uploadUsbFileInput.click(); });
    uploadUsbDropzone.addEventListener('keydown', (e) => {
        if (e.key === 'Enter' || e.key === ' ') {
            e.preventDefault();
            if (uploadUsbFileInput) uploadUsbFileInput.click();
        }
    });
    uploadUsbDropzone.addEventListener('dragover', (e) => {
        e.preventDefault();
        uploadUsbDropzone.classList.add('dragover');
    });
    uploadUsbDropzone.addEventListener('dragleave', () => uploadUsbDropzone.classList.remove('dragover'));
    uploadUsbDropzone.addEventListener('drop', async (e) => {
        e.preventDefault();
        uploadUsbDropzone.classList.remove('dragover');
        const dropped = await extractDroppedFiles(e.dataTransfer, { filterDecryptFiles: false });
        if (dropped.length > 0) {
            uploadQueueFiles = dropped;
            updateUploadFilesSummary();
        }
    });
}
if (btnUploadClear) {
    btnUploadClear.addEventListener('click', () => {
        uploadQueueFiles = [];
        if (uploadUsbFileInput) uploadUsbFileInput.value = '';
        if (uploadUsbFolderInput) uploadUsbFolderInput.value = '';
        updateUploadFilesSummary();
    });
}
if (btnConfirmUploadUsb) {
    btnConfirmUploadUsb.addEventListener('click', () => {
        if (uploadInFlight || !uploadCurrentDir || uploadQueueFiles.length === 0) return;
        uploadInFlight = true;
        btnConfirmUploadUsb.disabled = true;
        btnConfirmUploadUsb.textContent = 'Uploading...';
        if (btnCancelUploadUsb) btnCancelUploadUsb.disabled = true;
        if (uploadProgressWrap) uploadProgressWrap.style.display = 'block';
        if (uploadProgressFill) {
            uploadProgressFill.style.background = '';
            uploadProgressFill.style.width = '0%';
        }
        if (uploadProgressMsg) uploadProgressMsg.textContent = 'Uploading files to TV USB drive...';

        const fd = new FormData();
        const relPaths = uploadQueueFiles.map(f => f._relPath || f.webkitRelativePath || f.name);
        fd.append('paths', JSON.stringify(relPaths));
        uploadQueueFiles.forEach(f => fd.append('file', f, f.name));

        const overwrite = chkUploadOverwrite && chkUploadOverwrite.checked ? '1' : '0';
        const url = '/api/storage/upload?path=' + encodeURIComponent(uploadCurrentDir) + '&overwrite=' + overwrite;

        const xhr = new XMLHttpRequest();
        xhr.open('POST', url, true);
        xhr.upload.onprogress = (ev) => {
            if (ev.lengthComputable && ev.total > 0) {
                const pct = Math.min(99, Math.round((ev.loaded / ev.total) * 100));
                if (uploadProgressFill) uploadProgressFill.style.width = pct + '%';
                if (uploadProgressMsg) uploadProgressMsg.textContent = `Uploading ${pct}% (${formatSizeBytes(ev.loaded)} / ${formatSizeBytes(ev.total)})`;
            }
        };
        xhr.onload = async () => {
            uploadInFlight = false;
            btnConfirmUploadUsb.textContent = '⬆ Upload to Folder';
            if (btnCancelUploadUsb) btnCancelUploadUsb.disabled = false;
            let data = {};
            try { data = JSON.parse(xhr.responseText || '{}'); } catch { data = { error: xhr.responseText }; }
            if (xhr.status >= 200 && xhr.status < 300 && !data.error) {
                if (uploadProgressFill) uploadProgressFill.style.width = '100%';
                logToTerminal(`[Web] Uploaded ${data.count} file(s) (${formatSizeBytes(data.totalBytes)}) to ${data.targetDir}`);
                closeUploadUsbModal();
                await loadStorages();
                if (selectedStoragePath) {
                    await scanStorage(encodeURIComponent(selectedStoragePath));
                }
            } else {
                const errMsg = data.error || ('HTTP ' + xhr.status);
                if (uploadProgressFill) uploadProgressFill.style.background = 'var(--error)';
                if (uploadProgressMsg) uploadProgressMsg.textContent = 'Upload failed: ' + errMsg;
                btnConfirmUploadUsb.disabled = false;
                logToTerminal(`[Web Error] USB upload failed: ${errMsg}`);
            }
        };
        xhr.onerror = () => {
            uploadInFlight = false;
            btnConfirmUploadUsb.textContent = '⬆ Upload to Folder';
            btnConfirmUploadUsb.disabled = false;
            if (btnCancelUploadUsb) btnCancelUploadUsb.disabled = false;
            if (uploadProgressFill) uploadProgressFill.style.background = 'var(--error)';
            if (uploadProgressMsg) uploadProgressMsg.textContent = 'Network error during upload.';
            logToTerminal('[Web Error] USB upload failed: Network error.');
        };
        xhr.send(fd);
    });
}

async function decryptTvAndDownload(filePath, fileName, triggerBtn) {
    if (!filePath || isTvDecryptActive) return;
    isTvDecryptActive = true;
    if (triggerBtn) triggerBtn.disabled = true;
    logToTerminal(`[Web] Decrypt & Download started for ${fileName}...`);
    try {
        const res = await fetch('/api/decrypt-tv?download=1', {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ paths: [filePath], format: tvDriveFormat || 'zip' })
        });
        if (!res.ok) {
            const errTxt = await res.text();
            throw new Error(errTxt || ('HTTP ' + res.status));
        }
        let dlName = fileName.replace(/\.[^/.]+$/, '') + '.' + (tvDriveFormat || 'zip');
        const disp = res.headers.get('Content-Disposition');
        if (disp && disp.includes('filename=')) {
            const m = disp.match(/filename=['"]?([^'";]+)/);
            if (m && m[1]) dlName = m[1];
        }
        const blob = await res.blob();
        const url = window.URL.createObjectURL(blob);
        const a = document.createElement('a');
        a.href = url;
        a.download = dlName;
        document.body.appendChild(a);
        a.click();
        a.remove();
        setTimeout(() => window.URL.revokeObjectURL(url), 10000);
        logToTerminal(`[Web] Downloaded decrypted package: ${dlName} (${formatSizeBytes(blob.size)})`);
        if (isHistoryVisible) loadHistory();
    } catch (err) {
        logToTerminal(`[Web Error] Decrypt & Download failed: ${err.message}`);
    } finally {
        isTvDecryptActive = false;
        if (triggerBtn) triggerBtn.disabled = false;
    }
}

packagesTbody.addEventListener('click', (e) => {
    const inspectBtn = e.target.closest('.btn-inspect-tv');
    if (inspectBtn) {
        inspectTvArchive(inspectBtn.getAttribute('data-path'));
        return;
    }
    const rowDecDl = e.target.closest('.btn-row-decrypt-dl');
    if (rowDecDl) {
        decryptTvAndDownload(rowDecDl.getAttribute('data-path'), rowDecDl.getAttribute('data-name') || 'package', rowDecDl);
        return;
    }
    const delBtn = e.target.closest('.btn-delete-usb');
    if (delBtn) {
        openDeleteModal(delBtn.getAttribute('data-name') || 'file', delBtn.getAttribute('data-path') || '');
    }
});


btnRefreshStorages.addEventListener('click', loadStorages);


// Init Real-Time Log Streaming (includes live metrics) & Lightweight TV Summary
fetchStatus();
fetchMetrics();
initLogStream();
fetchTvSummary();
