const MAX_TERMINAL_LINES = 400;
let terminalLogLines = [];

function createHighlightedLogLine(rawLine) {
    const div = document.createElement('div');
    div.className = 'log-line';

    const lower = rawLine.toLowerCase();
    if (lower.includes('error]') || lower.includes('[fatal') || lower.includes('failed') || lower.includes('denied') || lower.includes('exception')) {
        div.classList.add('log-line-err');
    } else if (lower.includes('[cancelled]') || lower.includes('cancelled')) {
        div.classList.add('log-line-cancel');
    } else if (lower.includes('warning') || lower.includes('[recovery]')) {
        div.classList.add('log-line-warn');
    } else if (lower.includes('100%]') || lower.includes('successfully') || lower.includes('decrypted on tv') || lower.includes('created clean') || lower.includes('packed ')) {
        div.classList.add('log-line-ok');
    }

    const tokenRe = /(\[\d{2}:\d{2}:\d{2}\]|\[[^\]]+\]|(?:\/[A-Za-z0-9._\-\/ ()]+(?:\.(?:spm|tmg|zip|wgt|license|log|json|xml))?)|\b[A-Za-z0-9._-]+\.(?:spm|tmg|zip|wgt|license)\b)/gi;
    let lastIdx = 0;
    let m;
    while ((m = tokenRe.exec(rawLine)) !== null) {
        if (m.index > lastIdx) {
            div.appendChild(document.createTextNode(rawLine.slice(lastIdx, m.index)));
        }
        const tok = m[0];
        const span = document.createElement('span');
        if (/^\[\d{2}:\d{2}:\d{2}\]$/.test(tok)) {
            span.className = 'log-ts';
        } else if (tok.startsWith('[') && tok.endsWith(']')) {
            const tl = tok.toLowerCase();
            if (tl.includes('error') || tl.includes('fatal')) span.className = 'log-tag-err';
            else if (tl.includes('cancel')) span.className = 'log-tag-cancel';
            else if (tl.includes('warn') || tl.includes('recovery')) span.className = 'log-tag-warn';
            else if (tl.includes('progress:')) span.className = tl.includes('100%') ? 'log-tag-ok' : 'log-tag-prog';
            else if (tl.includes('service') || tl.includes('http') || tl.includes('autostart')) span.className = 'log-tag-sys';
            else span.className = 'log-tag';
        } else if (tok.startsWith('/')) {
            span.className = 'log-path';
        } else {
            span.className = 'log-ext';
        }
        span.textContent = tok;
        div.appendChild(span);
        lastIdx = tokenRe.lastIndex;
    }
    if (lastIdx < rawLine.length) {
        div.appendChild(document.createTextNode(rawLine.slice(lastIdx)));
    }
    return div;
}

let currentLogLevel = 'all';
let currentLogQuery = '';

function matchesLogFilter(line) {
    const lower = String(line || '').toLowerCase();
    if (currentLogQuery && !lower.includes(currentLogQuery)) return false;
    if (currentLogLevel === 'err') {
        return lower.includes('error]') || lower.includes('[fatal') || lower.includes('failed') || lower.includes('denied') || lower.includes('exception');
    }
    if (currentLogLevel === 'warn') {
        return lower.includes('warning') || lower.includes('[recovery]') || lower.includes('[cancelled]');
    }
    if (currentLogLevel === 'drm') {
        return lower.includes('decrypt') || lower.includes('license') || lower.includes('progress:') || lower.includes('.spm') || lower.includes('.tmg');
    }
    return true;
}

function renderAllTerminalLogs() {
    terminalLogs.innerHTML = '';
    const frag = document.createDocumentFragment();
    terminalLogLines.forEach(l => {
        if (matchesLogFilter(l)) frag.appendChild(createHighlightedLogLine(l));
    });
    terminalLogs.appendChild(frag);
    terminalLogs.scrollTop = terminalLogs.scrollHeight;
}

function appendTerminalLog(line) {
    if (!line) return;
    if (terminalLogLines.length === 0 && terminalLogs.textContent === 'Connecting to TV engine...') {
        terminalLogs.innerHTML = '';
    }
    const split = String(line).split('\n');
    for (const part of split) {
        if (!part) continue;
        terminalLogLines.push(part);
        if (matchesLogFilter(part)) {
            terminalLogs.appendChild(createHighlightedLogLine(part));
        }
    }
    while (terminalLogLines.length > MAX_TERMINAL_LINES) {
        terminalLogLines.shift();
        if (currentLogLevel === 'all' && !currentLogQuery && terminalLogs.firstChild) {
            terminalLogs.removeChild(terminalLogs.firstChild);
        }
    }
    terminalLogs.scrollTop = terminalLogs.scrollHeight;
}

const logLevelFilters = document.getElementById('log-level-filters');
if (logLevelFilters) {
    logLevelFilters.addEventListener('click', (e) => {
        const btn = e.target.closest('.log-filter-btn[data-level]');
        if (!btn) return;
        currentLogLevel = btn.getAttribute('data-level') || 'all';
        logLevelFilters.querySelectorAll('.log-filter-btn').forEach(b => b.classList.toggle('active', b === btn));
        renderAllTerminalLogs();
    });
}
const logSearchInput = document.getElementById('log-search-input');
if (logSearchInput) {
    logSearchInput.addEventListener('input', () => {
        currentLogQuery = (logSearchInput.value || '').toLowerCase().trim();
        renderAllTerminalLogs();
    });
}

function applyProgressUpdate(pct, msg) {
    if (isRemoteDecryptActive && progressContainer && progressContainer.style.display !== 'none') {
        progressFill.style.width = Math.max(0, Math.min(100, pct)) + '%';
        if (progressMsg && msg) progressMsg.textContent = msg;
    }
}

// Real-Time Logs via Server-Sent Events (SSE) with Polling Fallback
let logEventSource = null;
let sseErrorCount = 0;
let pollingIntervalId = null;
function initLogStream() {
    if (window.EventSource && sseErrorCount < 3) {
        try {
            logEventSource = new EventSource('/api/logs/stream');
            logEventSource.onopen = function() {
                sseErrorCount = 0;
                if (metricsIntervalId !== null) {
                    clearInterval(metricsIntervalId);
                    metricsIntervalId = null;
                }
            };
            logEventSource.addEventListener('metrics', function(e) {
                try {
                    if (!document.hidden && typeof renderMetrics === 'function') {
                        renderMetrics(JSON.parse(e.data));
                    }
                } catch {}
            });
            logEventSource.addEventListener('progress', function(e) {
                try {
                    const p = JSON.parse(e.data);
                    if (typeof p.percent === 'number') {
                        applyProgressUpdate(p.percent, p.message || '');
                    }
                } catch {}
            });
            logEventSource.onmessage = function(e) {
                if (e.data && e.data.trim()) {
                    appendTerminalLog(e.data);

                    const progMatch = e.data.match(/\[Progress:\s*(\d+)%\]\s*(.*)/i);
                    if (progMatch) {
                        applyProgressUpdate(parseInt(progMatch[1], 10), progMatch[2]);
                    }
                }
            };
            logEventSource.onerror = function() {
                if (logEventSource) {
                    logEventSource.close();
                    logEventSource = null;
                }
                sseErrorCount++;
                if (sseErrorCount >= 3) {
                    if (!pollingIntervalId) {
                        fetchLogs();
                        pollingIntervalId = setInterval(fetchLogs, 4000);
                    }
                    if (metricsIntervalId === null) {
                        metricsIntervalId = setInterval(fetchMetrics, 3000);
                    }
                    return;
                }
                setTimeout(initLogStream, 6000);
            };
            return;
        } catch (e) {}
    }
    if (!pollingIntervalId) {
        fetchLogs();
        pollingIntervalId = setInterval(fetchLogs, 4000);
    }
    if (metricsIntervalId === null) {
        metricsIntervalId = setInterval(fetchMetrics, 3000);
    }
}

async function fetchLogs() {
    try {
        const res = await fetch('/api/logs');
        if (!res.ok) return;
        const logs = await res.json();
        if (Array.isArray(logs)) {
            terminalLogLines = logs.slice(-MAX_TERMINAL_LINES);
            renderAllTerminalLogs();
        }
    } catch (e) {}
}

function logToTerminal(msg) {
    appendTerminalLog(msg);
}

document.getElementById('btn-clear-logs').addEventListener('click', async () => {
    terminalLogLines = [];
    terminalLogs.innerHTML = '';
    try {
        await fetch('/api/logs', { method: 'DELETE' });
    } catch {}
});

document.getElementById('btn-export-logs').addEventListener('click', () => {
    const logsText = terminalLogLines.join('\n');
    if (!logsText || logsText.trim() === '') {
        // If local terminal is empty or connecting, try downloading directly from server API
        window.location.href = '/api/logs/export';
        return;
    }
    const now = new Date();
    const yyyy = now.getUTCFullYear();
    const mm = String(now.getUTCMonth() + 1).padStart(2, '0');
    const dd = String(now.getUTCDate()).padStart(2, '0');
    const hh = String(now.getUTCHours()).padStart(2, '0');
    const min = String(now.getUTCMinutes()).padStart(2, '0');
    const ss = String(now.getUTCSeconds()).padStart(2, '0');
    const filename = `tizen-spm-kit-logs_${yyyy}${mm}${dd}_${hh}${min}${ss}.log`;

    const blob = new Blob([logsText], { type: 'text/plain;charset=utf-8' });
    const url = URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = url;
    a.download = filename;
    document.body.appendChild(a);
    a.click();
    document.body.removeChild(a);
    setTimeout(() => URL.revokeObjectURL(url), 10000);
});


window.addEventListener('pagehide', () => {
    if (logEventSource) {
        logEventSource.close();
        logEventSource = null;
    }
});
