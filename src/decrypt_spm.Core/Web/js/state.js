let selectedFiles = [];
let rawStorages = [];
let scannedPackages = [];
let selectedStoragePath = '';
let isDrivesVisible = false;
let isInfoVisible = false;
let tvInfoData = null;
let activeTab = 'all';
let metricsIntervalId = null;
let showAllFiles = false;
let tvFilesFilterQuery = '';
let otherFilesTruncated = false;

function escapeHtml(str) {
    if (str === null || str === undefined) return '';
    return String(str)
        .replace(/&/g, '&amp;')
        .replace(/</g, '&lt;')
        .replace(/>/g, '&gt;')
        .replace(/"/g, '&quot;')
        .replace(/'/g, '&#039;');
}

// DOM Elements
const dropzone = document.getElementById('dropzone');
const fileInput = document.getElementById('file-input');
const selectedFilesList = document.getElementById('selected-files-list');
const validationBanner = document.getElementById('validation-banner');
const btnRemoteDecrypt = document.getElementById('btn-remote-decrypt');
const btnInspectUpload = document.getElementById('btn-inspect-upload');
const btnClearFiles = document.getElementById('btn-clear-files');
const progressContainer = document.getElementById('progress-container');
const progressFill = document.getElementById('progress-fill');
const progressMsg = document.getElementById('progress-msg');
const terminalLogs = document.getElementById('terminal-logs');
const btnToggleDrives = document.getElementById('btn-toggle-drives');
const cardTvDrives = document.getElementById('card-tv-drives');
const chkShowInternal = document.getElementById('chk-show-internal');
const chkShowAllFiles = document.getElementById('chk-show-all-files');
const tvFilesFilter = document.getElementById('tv-files-filter');
const btnOpenUploadUsb = document.getElementById('btn-open-upload-usb');
const storagesTbody = document.getElementById('storages-tbody');
const packagesTbody = document.getElementById('packages-tbody');
const btnRefreshStorages = document.getElementById('btn-refresh-storages');
const btnDecryptTv = document.getElementById('btn-decrypt-tv');
const chkAll = document.getElementById('chk-all');
const btnToggleInfo = document.getElementById('btn-toggle-info');
const cardTvInfo = document.getElementById('card-tv-info');
const diagContent = document.getElementById('diag-content');
const btnRefreshTvInfo = document.getElementById('btn-refresh-tv-info');
const btnToggleHistory = document.getElementById('btn-toggle-history');
const cardHistory = document.getElementById('history-section');
const historyTbody = document.getElementById('history-tbody');
const btnRefreshHistory = document.getElementById('btn-refresh-history');
const btnClearHistory = document.getElementById('btn-clear-history');
let isHistoryVisible = false;

// Toggle TV Info Section
btnToggleInfo.addEventListener('click', () => {
    isInfoVisible = !isInfoVisible;
    cardTvInfo.style.display = isInfoVisible ? 'flex' : 'none';
    btnToggleInfo.classList.toggle('active', isInfoVisible);
    if (isInfoVisible && !tvInfoData) {
        fetchTvInfo();
    }
});

// Toggle TV Drives Section
btnToggleDrives.addEventListener('click', () => {
    isDrivesVisible = !isDrivesVisible;
    cardTvDrives.style.display = isDrivesVisible ? 'flex' : 'none';
    btnToggleDrives.classList.toggle('active', isDrivesVisible);
    if (isDrivesVisible && rawStorages.length === 0) {
        loadStorages();
    }
});

// Toggle History Section
btnToggleHistory.addEventListener('click', () => {
    isHistoryVisible = !isHistoryVisible;
    cardHistory.style.display = isHistoryVisible ? 'flex' : 'none';
    btnToggleHistory.classList.toggle('active', isHistoryVisible);
    if (isHistoryVisible) {
        loadHistory();
    }
});


const btnCancelTv = document.getElementById('btn-cancel-tv');
const tvOutputsBanner = document.getElementById('tv-outputs-banner');
let remoteFormat = 'zip';
let tvDriveFormat = 'zip';
try {
    const savedRemoteFmt = localStorage.getItem('spm_remote_fmt');
    if (savedRemoteFmt === 'zip' || savedRemoteFmt === 'wgt') remoteFormat = savedRemoteFmt;
    const savedTvFmt = localStorage.getItem('spm_tv_fmt');
    if (savedTvFmt === 'zip' || savedTvFmt === 'wgt') tvDriveFormat = savedTvFmt;
    if (chkShowInternal && localStorage.getItem('spm_show_internal') === '1') chkShowInternal.checked = true;
    if (chkShowAllFiles && localStorage.getItem('spm_show_all_files') === '1') {
        chkShowAllFiles.checked = true;
        showAllFiles = true;
    }
} catch {}

async function requestServerCancel() {
    try {
        await fetch('/api/decrypt/cancel', { method: 'POST' });
    } catch {}
}

function formatSizeBytes(bytes) {
    if (!bytes || bytes <= 0) return '0 B';
    if (bytes >= 1048576) return (bytes / 1048576).toFixed(2) + ' MB';
    if (bytes >= 1024) return Math.round(bytes / 1024) + ' KB';
    return bytes + ' B';
}
