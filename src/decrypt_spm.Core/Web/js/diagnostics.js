async function loadHistory() {
    try {
        historyTbody.innerHTML = '<tr><td colspan="6" style="text-align:center;">Loading history...</td></tr>';
        const res = await fetch('/api/history');
        if (!res.ok) throw new Error('HTTP ' + res.status);
        const list = await res.json();
        renderHistoryTable(list);
    } catch (e) {
        historyTbody.innerHTML = `<tr><td colspan="6" style="color:var(--error);">Failed to load history: ${escapeHtml(e.message)}</td></tr>`;
    }
}

function renderHistoryTable(items) {
    historyTbody.innerHTML = '';
    if (!Array.isArray(items) || items.length === 0) {
        historyTbody.innerHTML = '<tr><td colspan="6" style="text-align: center; color: var(--text-muted);">No history recorded yet</td></tr>';
        return;
    }
    items.forEach(r => {
        const tr = document.createElement('tr');
        const statusBadge = r.success 
            ? '<span class="badge badge-ready">SUCCESS</span>' 
            : '<span class="badge badge-err">FAILED</span>';
        const details = r.success 
            ? (r.outputSize ? escapeHtml(r.outputSize) : 'OK') 
            : `<span style="color:var(--error);">${escapeHtml(r.errorMessage || 'Error')}</span>`;
        tr.innerHTML = `
            <td style="font-size:11px; color:var(--text-muted);">${escapeHtml(r.timestamp)}</td>
            <td><strong>${escapeHtml(r.packageName)}</strong></td>
            <td><span class="badge badge-archive">${escapeHtml(r.targetFormat)}</span></td>
            <td>${r.durationMs} ms</td>
            <td>${statusBadge}</td>
            <td>${details}</td>
        `;
        historyTbody.appendChild(tr);
    });
}

btnRefreshHistory.addEventListener('click', loadHistory);
btnClearHistory.addEventListener('click', async () => {
    try {
        await fetch('/api/history', { method: 'DELETE' });
        loadHistory();
    } catch (e) {}
});

// Diagnostics Tabs
document.querySelectorAll('.diag-tab-btn').forEach(btn => {
    btn.addEventListener('click', () => {
        document.querySelectorAll('.diag-tab-btn').forEach(b => b.classList.remove('active'));
        btn.classList.add('active');
        activeTab = btn.getAttribute('data-tab');
        renderDiagnosticsPanels();
    });
});

btnRefreshTvInfo.addEventListener('click', fetchTvInfo);

function updateHeaderModel(d) {
    const el = document.getElementById('header-tv-model');
    if (!el || !d) return;
    const model = d.exactModelName || d.modelName || 'Samsung Smart TV';
    const diag = d.displayDiagonal ? ` • ${d.displayDiagonal}` : '';
    const fw = d.firmwareVersion ? ` • FW: ${d.firmwareVersion}` : (d.systemSettings && d.systemSettings.firmwareVersion ? ` • FW: ${d.systemSettings.firmwareVersion}` : '');
    const os = d.platformVersion ? ` • ${d.platformVersion.split('\n')[0].replace(/^Tizen\d+\/TV/i, 'Tizen')}` : '';
    el.textContent = `${model}${diag}${fw}${os}`;
}

// Fast startup summary (avoids full SQLite/net/device scan until Diagnostics tab is opened)
async function fetchTvSummary() {
    try {
        const res = await fetch('/api/tv-info?summary=1');
        if (!res.ok) return;
        const summary = await res.json();
        updateHeaderModel(summary);
    } catch {}
}

// Fetch Diagnostics from TV
async function fetchTvInfo() {
    try {
        const res = await fetch('/api/tv-info');
        if (!res.ok) return;
        tvInfoData = await res.json();
        updateHeaderModel(tvInfoData);
        renderDiagnosticsPanels();
    } catch (err) {
        diagContent.innerHTML = `<div style="color: var(--error); padding: 16px; text-align: center;">Failed to query TV diagnostics: ${escapeHtml(err.message)}</div>`;
    }
}

function renderDiagnosticsPanels() {
    if (!tvInfoData) return;
    const d = tvInfoData;

    const totalMb = parseInt(d.totalRamMb) || 0;
    const availMb = parseInt(d.availableRamMb) || 0;
    const freeMb = parseInt(d.freeRamMb) || 0;
    const cachedMb = (parseInt(d.cachedRamMb) || 0) + (parseInt(d.buffersRamMb) || 0);
    const usedMb = totalMb > 0 ? Math.max(0, totalMb - availMb) : 0;

    const usedPct = totalMb > 0 ? Math.round((usedMb * 100) / totalMb) : 0;
    const cachedPct = totalMb > 0 ? Math.round((cachedMb * 100) / totalMb) : 0;
    const freePct = totalMb > 0 ? Math.max(0, 100 - usedPct - cachedPct) : 0;

    const featBadges = (d.cpuFeatures || '').split(' ')
        .filter(f => f.length > 0)
        .map(f => `<span class="badge-feat">${escapeHtml(f)}</span>`)
        .join('');

    let storageHtml = '';
    if (Array.isArray(d.storageDrives) && d.storageDrives.length > 0) {
        storageHtml = `
            <table class="diag-table">
                <thead>
                    <tr>
                        <th>Drive / Partition</th>
                        <th>Mount</th>
                        <th>FS</th>
                        <th>Free / Total</th>
                        <th>Usage</th>
                    </tr>
                </thead>
                <tbody>
                    ${d.storageDrives.map(drv => `
                        <tr>
                            <td><strong>${escapeHtml(drv.name)}</strong> ${drv.isExternal ? '<span class="badge badge-usb">USB</span>' : ''}</td>
                            <td><code>${escapeHtml(drv.mountPoint)}</code></td>
                            <td>${escapeHtml(drv.fileSystemType)}</td>
                            <td><span style="color:var(--success);">${escapeHtml(drv.freeSpace)}</span> / ${escapeHtml(drv.totalSpace)}</td>
                            <td>
                                <div style="display:flex;align-items:center;gap:6px;">
                                    <div style="flex:1;height:5px;background:rgba(255,255,255,0.1);border-radius:3px;overflow:hidden;">
                                        <div style="width:${drv.usedPercent}%;height:100%;background:${drv.usedPercent > 85 ? 'var(--error)' : 'var(--accent)'};"></div>
                                    </div>
                                    <span style="font-size:11px;">${drv.usedPercent}%</span>
                                </div>
                            </td>
                        </tr>
                    `).join('')}
                </tbody>
            </table>
        `;
    }

    let netTableHtml = '';
    if (Array.isArray(d.networkInterfaces) && d.networkInterfaces.length > 0) {
        netTableHtml = `
            <div style="margin-top: 14px; margin-bottom: 6px; font-weight: 700; font-size: 13px; color: var(--accent);">📡 Detected Physical Network Adapters & Chipsets</div>
            <table class="diag-table" style="margin-top: 6px;">
                <thead>
                    <tr>
                        <th>Adapter</th>
                        <th>Hardware Vendor & Chipset</th>
                        <th>Driver</th>
                        <th>Physical MAC (OUI)</th>
                        <th>IPv4 Address</th>
                        <th>Speed & Duplex</th>
                        <th>Status</th>
                        <th>Traffic</th>
                    </tr>
                </thead>
                <tbody>
                    ${d.networkInterfaces.map(n => {
                        const isUp = n.status === 'Up';
                        const icon = n.name.startsWith('wlan') ? '📶' : n.name.startsWith('eth') ? '🔌' : '📡';
                        return `
                            <tr>
                                <td><strong>${icon} ${escapeHtml(n.name)}</strong>${n.interfaceType ? `<br><span style="font-size:10px;color:var(--text-muted);">${escapeHtml(n.interfaceType)}</span>` : ''}</td>
                                <td>
                                    ${n.vendor ? `<strong style="color:var(--text);">${escapeHtml(n.vendor)}</strong>` : ''}
                                    ${n.hardwareModel ? `${n.vendor ? '<br>' : ''}<span style="font-size:11px;color:var(--accent);">${escapeHtml(n.hardwareModel)}</span>` : ''}
                                </td>
                                <td>${n.driver ? `<span class="badge badge-feat">${escapeHtml(n.driver)}</span>` : ''}</td>
                                <td>${n.macAddress ? `<code>${escapeHtml(n.macAddress)}</code>` : ''}${n.macOui ? `<br><span style="font-size:10px;color:var(--text-muted);">${escapeHtml(n.macOui)}</span>` : ''}</td>
                                <td style="color:var(--success);font-weight:600;">${escapeHtml(n.ipAddress || '—')}</td>
                                <td style="font-size:11px;">${escapeHtml(n.speed || '')}${(n.duplex || n.mtu) ? `${n.speed ? '<br>' : ''}<span style="color:var(--text-muted);">${[n.duplex, n.mtu ? 'MTU ' + n.mtu : ''].filter(Boolean).map(escapeHtml).join(' • ')}</span>` : ''}</td>
                                <td><span class="badge ${isUp ? 'badge-ready' : 'badge-err'}">${escapeHtml(n.status)}</span></td>
                                <td style="font-size:11px;color:var(--text-muted);white-space:nowrap;">
                                    ↓ ${escapeHtml(n.rxTraffic || '0 B')}<br>↑ ${escapeHtml(n.txTraffic || '0 B')}
                                </td>
                            </tr>
                        `;
                    }).join('')}
                </tbody>
            </table>
        `;
    }

    let html = '';

    // 0. TV Hardware, Display & System Diagnostics
    if (activeTab === 'all' || activeTab === 'system') {
        const ss = d.systemSettings || {};
        html += `
            <div class="diag-panel">
                <div class="diag-panel-title">📺 Samsung TV Hardware, Display & System Diagnostics</div>
                <table class="diag-kv-table">
                    <!-- Factory & Support Identifiers -->
                    <tr>
                        <td class="diag-kv-label"><strong>MN</strong> <span style="font-size:11px;color:var(--text-muted);">(Model Name)</span></td>
                        <td class="diag-kv-value" style="color:var(--accent);font-weight:700;font-size:14px;">${escapeHtml(ss.modelName || d.exactModelName || d.modelName || 'N/A')}</td>
                    </tr>
                    <tr>
                        <td class="diag-kv-label"><strong>PD</strong> <span style="font-size:11px;color:var(--text-muted);">(Production Date)</span></td>
                        <td class="diag-kv-value" style="color:var(--success);font-weight:600;">${escapeHtml(ss.productionDate || 'N/A')}</td>
                    </tr>
                    ${ss.serialNumber ? `<tr>
                        <td class="diag-kv-label"><strong>SN</strong> <span style="font-size:11px;color:var(--text-muted);">(Serial Number)</span></td>
                        <td class="diag-kv-value"><code>${escapeHtml(ss.serialNumber)}</code></td>
                    </tr>` : ''}
                    <tr>
                        <td class="diag-kv-label"><strong>FW</strong> <span style="font-size:11px;color:var(--text-muted);">(Firmware Version)</span></td>
                        <td class="diag-kv-value"><strong style="color:var(--accent);">${escapeHtml(ss.firmwareVersion || d.firmwareVersion || 'N/A')}</strong> ${d.firmwareBuild ? `<span class="badge badge-ready">Build ${escapeHtml(d.firmwareBuild)}</span>` : ''}</td>
                    </tr>
                    <tr>
                        <td class="diag-kv-label"><strong>FC</strong> <span style="font-size:11px;color:var(--text-muted);">(Firmware Code)</span></td>
                        <td class="diag-kv-value"><code>${escapeHtml(ss.firmwareCode || 'N/A')}</code></td>
                    </tr>
                    <tr>
                        <td class="diag-kv-label"><strong>MI</strong> <span style="font-size:11px;color:var(--text-muted);">(Micom / Platform Identifier)</span></td>
                        <td class="diag-kv-value"><code>${escapeHtml(ss.modelInfo || d.soCPlatform || 'N/A')}</code></td>
                    </tr>
                    <tr>
                        <td class="diag-kv-label"><strong>LS</strong> <span style="font-size:11px;color:var(--text-muted);">(Location Set / Country Region)</span></td>
                        <td class="diag-kv-value"><span class="badge badge-feat">${escapeHtml(ss.locationSet || d.regionName || d.countryCode || 'N/A')}</span></td>
                    </tr>
                    ${d.tizenId ? `<tr>
                        <td class="diag-kv-label">Tizen ID</td>
                        <td class="diag-kv-value"><code>${escapeHtml(d.tizenId)}</code></td>
                    </tr>` : ''}
                    <tr>
                        <td class="diag-kv-label"><strong>MA</strong> <span style="font-size:11px;color:var(--text-muted);">(Wired Ethernet MAC Address)</span></td>
                        <td class="diag-kv-value"><code>${escapeHtml(ss.macAddress || 'N/A')}</code></td>
                    </tr>
                    ${ss.ampPeqVersion ? `<tr>
                        <td class="diag-kv-label">AMP PEQ Version <span style="font-size:11px;color:var(--text-muted);">(/factory_peq)</span></td>
                        <td class="diag-kv-value"><code>${escapeHtml(ss.ampPeqVersion)}</code></td>
                    </tr>` : ''}
                    ${ss.factoryDataVersion ? `<tr>
                        <td class="diag-kv-label">Factory Data Version</td>
                        <td class="diag-kv-value"><code>${escapeHtml(ss.factoryDataVersion)}</code></td>
                    </tr>` : ''}
                    ${ss.tconDataVersion ? `<tr>
                        <td class="diag-kv-label">T-CON Data Version</td>
                        <td class="diag-kv-value"><code>${escapeHtml(ss.tconDataVersion)}</code></td>
                    </tr>` : ''}
                    ${d.micomController ? `<tr>
                        <td class="diag-kv-label">Micom / Hardware RTC</td>
                        <td class="diag-kv-value"><code>${escapeHtml(d.micomController)}</code></td>
                    </tr>` : ''}
                    ${d.panelLinkStatus ? `<tr>
                        <td class="diag-kv-label">Display Panel Link</td>
                        <td class="diag-kv-value"><span class="badge badge-ready">${escapeHtml(d.panelLinkStatus)}</span></td>
                    </tr>` : ''}

                    <!-- Display Panel & Capabilities -->
                    <tr>
                        <td class="diag-kv-label">Device Friendly Name</td>
                        <td class="diag-kv-value">${escapeHtml(d.deviceFriendlyName || 'Samsung Smart TV')}</td>
                    </tr>
                    <tr>
                        <td class="diag-kv-label">Screen Diagonal & Size</td>
                        <td class="diag-kv-value" style="color: var(--accent); font-weight: 600;">${escapeHtml(d.displayDiagonal || 'Auto / N/A')}</td>
                    </tr>
                    <tr>
                        <td class="diag-kv-label">Panel Native Resolution</td>
                        <td class="diag-kv-value">${escapeHtml(d.displayResolution || d.screenResolution || 'Auto (Panel Native)')}</td>
                    </tr>

                    <!-- Platform & OS Environment -->
                    <tr>
                        <td class="diag-kv-label">Tizen OS Release</td>
                        <td class="diag-kv-value">${escapeHtml(d.platformVersion || 'Tizen')}</td>
                    </tr>
                    <tr>
                        <td class="diag-kv-label">Linux Kernel</td>
                        <td class="diag-kv-value">${escapeHtml(d.kernelVersion || d.osDescription || 'Linux')}</td>
                    </tr>
                    ${d.thermalStatus ? `<tr>
                        <td class="diag-kv-label">SoC Thermal Sensors</td>
                        <td class="diag-kv-value" style="color:var(--warning);font-weight:600;">🌡️ ${escapeHtml(d.thermalStatus)}</td>
                    </tr>` : ''}
                    <tr>
                        <td class="diag-kv-label">Developer Mode Status</td>
                        <td class="diag-kv-value" style="color: var(--success); font-weight: 600;">${escapeHtml(d.developerMode || 'Disabled')}</td>
                    </tr>
                    <tr>
                        <td class="diag-kv-label">System UI Language</td>
                        <td class="diag-kv-value">${escapeHtml(d.language || 'System')}</td>
                    </tr>
                    <tr>
                        <td class="diag-kv-label">SmartHub Agreement</td>
                        <td class="diag-kv-value">${escapeHtml(d.smartHubAgreement || 'Standard')}</td>
                    </tr>
                    <tr>
                        <td class="diag-kv-label">Supported Smart Features</td>
                        <td class="diag-kv-value" style="font-size: 12px; color: var(--text-muted);">${escapeHtml(d.supportedFeatures || 'Standard Smart TV')}</td>
                    </tr>
                    <tr>
                        <td class="diag-kv-label">System Time & Zone</td>
                        <td class="diag-kv-value">${escapeHtml(d.systemTime || 'N/A')} <span style="color: var(--text-muted); font-size: 11px;">(${escapeHtml(d.timeZone || 'Local')})</span></td>
                    </tr>
                    <tr>
                        <td class="diag-kv-label">System Uptime</td>
                        <td class="diag-kv-value" style="color: var(--success);">${escapeHtml(d.uptime || 'Active')}</td>
                    </tr>
                    <tr>
                        <td class="diag-kv-label">Network Hostname</td>
                        <td class="diag-kv-value">${escapeHtml(d.hostname || 'SmartTV')}</td>
                    </tr>
                </table>
            </div>
        `;
    }

    // 1. Connected Devices (HDMI, USB, Bluetooth, Tuners)
    if (activeTab === 'all' || activeTab === 'devices') {
        let devHtml = '';
        if (Array.isArray(d.connectedDevices) && d.connectedDevices.length > 0) {
            devHtml = `
                <table class="diag-table">
                    <thead>
                        <tr>
                            <th>Category</th>
                            <th>Port / Interface</th>
                            <th>Hardware / Device Name</th>
                            <th>Status</th>
                            <th>Details & Speed</th>
                        </tr>
                    </thead>
                    <tbody>
                        ${d.connectedDevices.map(dev => {
                            const stLow = (dev.status || '').toLowerCase();
                            const isConnected = !stLow.includes('disconnect') && !stLow.includes('no signal') && !stLow.includes('no cable') &&
                                (stLow.includes('connect') || stLow.includes('active') || stLow.includes('ready') || stLow.includes('paired'));
                            const icon = dev.category === 'HDMI' ? '📺' : dev.category === 'USB' ? '💾' : dev.category === 'Bluetooth' ? '📶' : dev.category === 'IR Remote' ? '📡' : dev.category === 'Tuner' ? '📡' : dev.category === 'Audio' ? '🎧' : '🔌';
                            return `
                                <tr>
                                    <td><strong>${icon} ${escapeHtml(dev.category)}</strong></td>
                                    <td style="font-weight:600;">${escapeHtml(dev.portOrId)}</td>
                                    <td style="color:var(--text); font-weight:600;">${escapeHtml(dev.name)}</td>
                                    <td><span class="badge ${isConnected ? 'badge-ready' : 'badge-err'}">${escapeHtml(dev.status)}</span></td>
                                    <td style="color:var(--text-muted); font-size:11px;">${escapeHtml(dev.details)}</td>
                                </tr>
                            `;
                        }).join('')}
                    </tbody>
                </table>
            `;
        } else {
            devHtml = '<div style="color:var(--text-muted); font-size:12px; padding:12px;">No external peripherals detected</div>';
        }

        html += `
            <div class="diag-panel">
                <div class="diag-panel-title">🔌 Connected Hardware & External Ports (HDMI, USB, Bluetooth, Tuner)</div>
                ${devHtml}
            </div>
        `;
    }



    if (activeTab === 'all' || activeTab === 'cpu') {
        html += `
            <div class="diag-panel">
                <div class="diag-panel-title">⚡ CPU & Processor Architecture</div>
                <table class="diag-kv-table">
                    <tr><td class="diag-kv-label">Processor / SoC</td><td class="diag-kv-value">${escapeHtml(d.cpuHardware || 'ARM Processor (Dynamic)')}</td></tr>
                    ${d.gpuHardware ? `<tr><td class="diag-kv-label">3D GPU Engine</td><td class="diag-kv-value" style="color:var(--accent);font-weight:600;">${escapeHtml(d.gpuHardware)}</td></tr>` : ''}
                    ${d.videoDecoders ? `<tr><td class="diag-kv-label">Hardware Video Codec</td><td class="diag-kv-value">${escapeHtml(d.videoDecoders)}</td></tr>` : ''}
                    ${d.audioHardware ? `<tr><td class="diag-kv-label">Audio DSP & AMP</td><td class="diag-kv-value">${escapeHtml(d.audioHardware)}</td></tr>` : ''}
                    <tr><td class="diag-kv-label">Cores & Architecture</td><td class="diag-kv-value">${d.processorCount} Cores • ${escapeHtml(d.architecture)}</td></tr>
                    <tr><td class="diag-kv-label">Real-Time CPU Usage</td><td class="diag-kv-value" style="color: var(--accent); font-weight: 700;">${escapeHtml(d.cpuUsagePercent || 'Active')}</td></tr>
                    <tr><td class="diag-kv-label">Clock Frequency</td><td class="diag-kv-value">${escapeHtml(d.cpuFrequency || 'Dynamic Scaling')}</td></tr>
                    <tr><td class="diag-kv-label">CPU Scaling Governor</td><td class="diag-kv-value">${escapeHtml(d.cpuGovernor || 'Dynamic Scaling (ondemand)')}</td></tr>
                    <tr><td class="diag-kv-label">BogoMIPS Rating</td><td class="diag-kv-value">${escapeHtml(d.cpuBogoMips || 'N/A')}</td></tr>
                    <tr><td class="diag-kv-label">System Load Averages</td><td class="diag-kv-value">${escapeHtml(d.loadAverages || 'N/A')}</td></tr>
                    <tr><td class="diag-kv-label">Thread Scheduling</td><td class="diag-kv-value">${escapeHtml(d.processScheduleStats || 'Normal')}</td></tr>
                    <tr><td class="diag-kv-label">Hardware Extensions</td><td class="diag-kv-value">${featBadges}</td></tr>
                </table>
            </div>
        `;
    }

    if (activeTab === 'all' || activeTab === 'memory') {
        html += `
            <div class="diag-panel">
                <div class="diag-panel-title">💾 Memory (RAM) & Swap Metrics</div>
                <div class="ram-meter-box">
                    <div class="ram-meter-header">
                        <span>Memory Allocation</span>
                        <span style="color: var(--accent); font-weight: 700;">${d.ramUsedPercent || usedPct}% Used of ${escapeHtml(d.totalRamMb)}</span>
                    </div>
                    <div class="ram-meter-bar">
                        <div class="ram-seg-used" style="width: ${usedPct}%;" title="Used RAM: ${usedMb} MB"></div>
                        <div class="ram-seg-cached" style="width: ${cachedPct}%;" title="Cached/Buffers: ${cachedMb} MB"></div>
                        <div class="ram-seg-free" style="width: ${freePct}%;" title="Free: ${freeMb} MB"></div>
                    </div>
                    <div class="ram-legend">
                        <span class="ram-legend-item"><i class="dot dot-used"></i> Used (${usedMb} MB)</span>
                        <span class="ram-legend-item"><i class="dot dot-cached"></i> Cached & Buffers (${cachedMb} MB)</span>
                        <span class="ram-legend-item"><i class="dot dot-free"></i> Available (${escapeHtml(d.availableRamMb || (availMb + ' MB'))})</span>
                    </div>
                </div>
                <table class="diag-kv-table">
                    <tr><td class="diag-kv-label">Physical Installed RAM</td><td class="diag-kv-value">${escapeHtml(d.totalRamMb)}</td></tr>
                    <tr><td class="diag-kv-label">Available Memory</td><td class="diag-kv-value" style="color: var(--success);">${escapeHtml(d.availableRamMb || (availMb + ' MB'))}</td></tr>
                    <tr><td class="diag-kv-label">Active Work Memory</td><td class="diag-kv-value">${escapeHtml(d.activeRamMb || 'Dynamic')}</td></tr>
                    <tr><td class="diag-kv-label">Buffer & Cache Pools</td><td class="diag-kv-value">${escapeHtml(d.cachedRamMb || 'N/A')} cached / ${escapeHtml(d.buffersRamMb || 'N/A')} buffers</td></tr>
                    <tr><td class="diag-kv-label">Shared Memory (Shmem)</td><td class="diag-kv-value">${escapeHtml(d.sharedRamMb || 'Dynamic')}</td></tr>
                    <tr><td class="diag-kv-label">Kernel Slab Cache</td><td class="diag-kv-value">${escapeHtml(d.memKernelSlab || 'Kernel Managed')}</td></tr>
                    <tr><td class="diag-kv-label">Dirty & Writeback Cache</td><td class="diag-kv-value">${escapeHtml(d.memDirtyAndWriteback || 'Normal')}</td></tr>
                    <tr><td class="diag-kv-label">Anonymous & Mapped</td><td class="diag-kv-value">${escapeHtml(d.memAnonAndMapped || 'Dynamic')}</td></tr>
                    <tr><td class="diag-kv-label">Virtual Swap Space</td><td class="diag-kv-value">${escapeHtml(d.swapInfo || 'None')}</td></tr>
                </table>
            </div>
        `;
    }

    if (activeTab === 'all' || activeTab === 'storage') {
        let emmcHtml = '';
        if (d.emmcModel || d.emmcWear || d.emmcHealth) {
            const ehLow = (d.emmcHealth || '').toLowerCase();
            const ehBadge = ehLow.includes('urgent') ? 'badge-err' : ehLow.includes('warn') ? 'badge-warn' : 'badge-ready';
            emmcHtml = `
                <table class="diag-kv-table" style="margin-bottom: 12px;">
                    ${d.emmcModel ? `<tr><td class="diag-kv-label">Internal eMMC Flash</td><td class="diag-kv-value"><strong>${escapeHtml(d.emmcModel)}</strong>${d.emmcVendor ? ` • ${escapeHtml(d.emmcVendor)}` : ''}${d.emmcDate ? ` (${escapeHtml(d.emmcDate)})` : ''}</td></tr>` : ''}
                    ${d.emmcWear ? `<tr><td class="diag-kv-label">eMMC Flash Wear</td><td class="diag-kv-value"><code>${escapeHtml(d.emmcWear)}</code></td></tr>` : ''}
                    ${d.emmcHealth ? `<tr><td class="diag-kv-label">eMMC Pre-EOL Health</td><td class="diag-kv-value"><span class="badge ${ehBadge}">${escapeHtml(d.emmcHealth)}</span></td></tr>` : ''}
                </table>
            `;
        }
        html += `
            <div class="diag-panel">
                <div class="diag-panel-title">💽 Storage Partitions, Flash Drives & eMMC Health</div>
                ${emmcHtml}
                ${storageHtml || '<div style="color:var(--text-muted); font-size:12px;">No storage partitions found</div>'}
            </div>
        `;
    }

    if (activeTab === 'all' || activeTab === 'network') {
        const wifiBandBadge = d.wifiBand ? `<span class="badge ${d.wifiBand.includes('5') ? 'badge-ready' : 'badge-package'}" style="font-weight:700;">📶 ${escapeHtml(d.wifiBand)}</span>` : '';
        html += `
            <div class="diag-panel">
                <div class="diag-panel-title">🌐 Network Configuration, Wi-Fi & Traffic</div>
                <table class="diag-kv-table">
                    ${d.networkType ? `<tr><td class="diag-kv-label">Active Connection Mode</td><td class="diag-kv-value" style="color: var(--accent); font-weight: 600;">${escapeHtml(d.networkType)}</td></tr>` : ''}
                    ${wifiBandBadge ? `<tr><td class="diag-kv-label">Wi-Fi Operating Band</td><td class="diag-kv-value">${wifiBandBadge}</td></tr>` : ''}
                    ${d.wifiChannel ? `<tr><td class="diag-kv-label">Wi-Fi Channel & Frequency</td><td class="diag-kv-value" style="font-weight:600;">${escapeHtml(d.wifiChannel)}</td></tr>` : ''}
                    ${d.wifiStandard ? `<tr><td class="diag-kv-label">Wi-Fi Standard</td><td class="diag-kv-value"><span class="badge badge-package">${escapeHtml(d.wifiStandard)}</span>${d.wifiChannelWidth ? ` <span class="badge badge-feat">${escapeHtml(d.wifiChannelWidth)}</span>` : ''}</td></tr>` : ''}
                    ${d.wifiCapabilities ? `<tr><td class="diag-kv-label">Wi-Fi Radio Capabilities</td><td class="diag-kv-value" style="font-size:12px;">${escapeHtml(d.wifiCapabilities)}</td></tr>` : ''}
                    ${d.wifiSignalRssi ? `<tr><td class="diag-kv-label">Signal Strength (RSSI)</td><td class="diag-kv-value" style="color: var(--success); font-weight: 600;">${escapeHtml(d.wifiSignalRssi)}</td></tr>` : ''}
                    ${d.wifiNoiseFloor ? `<tr><td class="diag-kv-label">Noise Floor</td><td class="diag-kv-value">${escapeHtml(d.wifiNoiseFloor)}</td></tr>` : ''}
                    ${d.wifiMimoStreams ? `<tr><td class="diag-kv-label">MIMO Spatial Streams</td><td class="diag-kv-value">${escapeHtml(d.wifiMimoStreams)}</td></tr>` : ''}
                    ${d.wifiSsid ? `<tr><td class="diag-kv-label">Wi-Fi Network (SSID)</td><td class="diag-kv-value"><strong>${escapeHtml(d.wifiSsid)}</strong>${d.wifiBssid && d.wifiBssid !== d.wifiSsid ? ` <span style="font-size:11px;color:var(--text-muted);">(BSSID: <code>${escapeHtml(d.wifiBssid)}</code>)</span>` : ''}</td></tr>` : ''}
                    ${d.wifiMac ? `<tr><td class="diag-kv-label">Wi-Fi Physical MAC</td><td class="diag-kv-value"><code>${escapeHtml(d.wifiMac)}</code></td></tr>` : ''}
                    <tr><td class="diag-kv-label">Active IPv4 Address</td><td class="diag-kv-value" style="color: var(--success); font-weight: 700;">${escapeHtml(d.activeIps)}</td></tr>
                    ${d.gateway && d.gateway !== 'N/A' ? `<tr><td class="diag-kv-label">Default Gateway</td><td class="diag-kv-value">${escapeHtml(d.gateway)}</td></tr>` : ''}
                    ${d.dnsServers ? `<tr><td class="diag-kv-label">DNS Nameservers</td><td class="diag-kv-value">${escapeHtml(d.dnsServers)}</td></tr>` : ''}
                    ${d.arpNeighborsCount ? `<tr>
                        <td class="diag-kv-label">ARP Table</td>
                        <td class="diag-kv-value">
                            <button type="button" class="btn-secondary" data-action="toggle-arp" style="padding: 3px 10px; font-size: 11px;">
                                📋 ${escapeHtml(d.arpNeighborsCount)} (Click to view)
                            </button>
                        </td>
                    </tr>` : ''}
                    ${d.socketStats ? `<tr><td class="diag-kv-label">Active Sockets</td><td class="diag-kv-value">${escapeHtml(d.socketStats)}</td></tr>` : ''}
                    <tr><td class="diag-kv-label">Embedded Web Server</td><td class="diag-kv-value">Port ${d.port} (REST API Active)</td></tr>
                </table>
                ${Array.isArray(d.arpNeighbors) && d.arpNeighbors.length > 0 ? `
                    <div id="arp-neighbors-wrap" style="display:none; margin-top: 12px; border: 1px solid var(--border); border-radius: 8px; overflow: hidden;">
                        <table class="diag-table" style="margin:0;">
                            <thead>
                                <tr><th>IPv4 Address</th><th>MAC Address</th><th>Interface</th></tr>
                            </thead>
                            <tbody>
                                ${d.arpNeighbors.map(a => `
                                    <tr>
                                        <td style="color:var(--success);font-weight:600;">${escapeHtml(a.ip)}</td>
                                        <td><code>${escapeHtml(a.mac)}</code></td>
                                        <td><span class="badge badge-feat">${escapeHtml(a.iface)}</span></td>
                                    </tr>
                                `).join('')}
                            </tbody>
                        </table>
                    </div>
                ` : ''}
                ${netTableHtml}
            </div>
        `;
    }

    if (activeTab === 'all' || activeTab === 'runtime') {
        html += `
            <div class="diag-panel">
                <div class="diag-panel-title">🛡️ Hardware DRM Subsystem & App Runtime</div>
                <table class="diag-kv-table">
                    <tr><td class="diag-kv-label">Hardware DRM Subsystem</td><td class="diag-kv-value" style="color: var(--accent);">${escapeHtml(d.drmStatus)}</td></tr>
                    <tr><td class="diag-kv-label">Runtime Framework</td><td class="diag-kv-value">${escapeHtml(d.frameworkDescription || '.NET CLR')}</td></tr>
                    <tr><td class="diag-kv-label">Process PID & Threads</td><td class="diag-kv-value">PID ${d.appPid} • ${d.appThreads} active threads</td></tr>
                    <tr><td class="diag-kv-label">Memory Footprint</td><td class="diag-kv-value">${escapeHtml(d.appMemoryMb)} Working Set • ${escapeHtml(d.appGcMemoryMb)} GC Managed Heap</td></tr>
                    <tr><td class="diag-kv-label">Garbage Collector</td><td class="diag-kv-value">${escapeHtml(d.appGcCollections || 'Active')}</td></tr>
                    <tr><td class="diag-kv-label">Thread Pool Capacity</td><td class="diag-kv-value">${escapeHtml(d.appThreadPool || 'Dynamic worker pool')}</td></tr>
                    <tr><td class="diag-kv-label">OOM Priority Score</td><td class="diag-kv-value">${escapeHtml(d.appOomScore || 'N/A')}</td></tr>
                    <tr><td class="diag-kv-label">Security Sandbox</td><td class="diag-kv-value">${escapeHtml(d.appSecurityLabel || 'Tizen Sandbox')}</td></tr>
                    ${d.appCertInfo ? `<tr><td class="diag-kv-label">Signing Certificate</td><td class="diag-kv-value"><code>${escapeHtml(d.appCertInfo)}</code></td></tr>` : ''}
                    <tr><td class="diag-kv-label">Engine Uptime</td><td class="diag-kv-value">${escapeHtml(d.appUptime || 'Active')}</td></tr>
                </table>
            </div>
        `;
    }

    if (activeTab === 'all' || activeTab === 'apps') {
        const appList = Array.isArray(d.installedAppDetails) ? d.installedAppDetails : [];

        const userCount = appList.filter(a => a.category === 'User Installed App').length;
        const sysCount = appList.length - userCount;

        html += `
            <div class="diag-panel">
                <div class="diag-panel-title">📱 Installed Applications & System Services (${appList.length} Packages)</div>
                <div style="display:flex; justify-content:space-between; align-items:center; margin-bottom:12px; gap:12px; flex-wrap:wrap;">
                    <div style="display:flex; gap:8px;" id="app-filter-tabs">
                        <button type="button" class="btn-secondary app-filter-btn ${currentAppCategoryFilter === 'all' ? 'active' : ''}" data-filter="all">All (${appList.length})</button>
                        <button type="button" class="btn-secondary app-filter-btn ${currentAppCategoryFilter === 'user' ? 'active' : ''}" data-filter="user">User Apps (${userCount})</button>
                        <button type="button" class="btn-secondary app-filter-btn ${currentAppCategoryFilter === 'system' ? 'active' : ''}" data-filter="system">System Services (${sysCount})</button>
                    </div>
                    <input type="text" id="app-search-input" value="${escapeHtml(currentAppSearchQuery)}" placeholder="🔍 Search apps by name or ID..." 
                           style="background:var(--bg); border:1px solid var(--border); border-radius:6px; color:var(--text); padding:6px 12px; font-size:12px; min-width:240px;">
                </div>
                <div class="table-container" style="max-height: 480px; overflow-y: auto;">
                    <table class="diag-table" id="installed-apps-table">
                        <thead>
                            <tr>
                                <th>Application Name</th>
                                <th>Package ID</th>
                                <th>Version</th>
                                <th>Runtime / Type</th>
                                <th>Category</th>
                                <th>Disk Size</th>
                                <th>Date</th>
                            </tr>
                        </thead>
                        <tbody id="installed-apps-tbody">
                            ${renderAppTableRows(appList)}
                        </tbody>
                    </table>
                </div>
            </div>
        `;
    }

    diagContent.innerHTML = html;
    applyAppFilters();
}

if (diagContent) {
    diagContent.addEventListener('click', (e) => {
        const arpBtn = e.target.closest('[data-action="toggle-arp"]');
        if (arpBtn) {
            const panel = document.getElementById('arp-table-container');
            if (panel) panel.style.display = panel.style.display === 'none' ? 'block' : 'none';
            return;
        }
        const filterBtn = e.target.closest('.app-filter-btn[data-filter]');
        if (filterBtn) {
            filterApps(filterBtn.getAttribute('data-filter') || 'all');
        }
    });
    diagContent.addEventListener('input', (e) => {
        if (e.target && e.target.id === 'app-search-input') {
            searchApps(e.target.value);
        }
    });
}

let currentAppCategoryFilter = 'all';
let currentAppSearchQuery = '';

window.renderAppTableRows = function(items) {
    if (!items || items.length === 0) {
        return '<tr><td colspan="7" style="text-align:center; color:var(--text-muted); padding:16px;">No applications found matching filter</td></tr>';
    }
    return items.map(app => {
        const isUser = app.category === 'User Installed App';
        const typeBadge = (app.appType || '').includes('.NET') ? 'badge-package' : (app.appType || '').includes('Native') ? 'badge-err' : 'badge-feat';
        const pkgId = app.packageId || '';
        return `
            <tr class="app-row" data-pkg="${escapeHtml(pkgId.toLowerCase())}" data-name="${escapeHtml((app.displayName || '').toLowerCase())}" data-cat="${isUser ? 'user' : 'system'}">
                <td>
                    <div style="display:flex; align-items:center; gap:8px;">
                        <span style="font-size:15px;">${isUser ? '🚀' : '⚙️'}</span>
                        <strong style="color:var(--text); font-size:13px;">${escapeHtml(app.displayName)}</strong>
                    </div>
                </td>
                <td><code style="font-size:11px;">${escapeHtml(pkgId)}</code></td>
                <td><span style="color:var(--text-muted); font-size:12px;">${escapeHtml(app.version)}</span></td>
                <td><span class="badge ${typeBadge}" style="font-size:10px;">${escapeHtml(app.appType)}</span></td>
                <td><span class="badge ${isUser ? 'badge-ready' : 'badge-archive'}" style="font-size:10px;">${escapeHtml(app.category)}</span></td>
                <td style="color:var(--accent); font-size:12px; font-weight:600;">${escapeHtml(app.size || '-')}</td>
                <td style="color:var(--text-muted); font-size:11px; white-space:nowrap;">${escapeHtml(app.installDate || '-')}</td>
            </tr>
        `;
    }).join('');
};

window.filterApps = function(cat) {
    currentAppCategoryFilter = cat;
    document.querySelectorAll('.app-filter-btn').forEach(btn => {
        btn.classList.toggle('active', btn.getAttribute('data-filter') === cat);
    });
    applyAppFilters();
};

window.searchApps = function(query) {
    currentAppSearchQuery = (query || '').toLowerCase().trim();
    applyAppFilters();
};

function applyAppFilters() {
    const rows = document.querySelectorAll('#installed-apps-tbody .app-row');
    rows.forEach(row => {
        const cat = row.getAttribute('data-cat');
        const pkg = row.getAttribute('data-pkg') || '';
        const name = row.getAttribute('data-name') || '';

        const matchesCat = currentAppCategoryFilter === 'all' || cat === currentAppCategoryFilter;
        const matchesSearch = !currentAppSearchQuery || pkg.includes(currentAppSearchQuery) || name.includes(currentAppSearchQuery);

        row.style.display = (matchesCat && matchesSearch) ? '' : 'none';
    });
}


function renderAutostartBadge(enabled) {
    const btn = document.getElementById('header-autostart-btn');
    if (!btn) return;
    btn.style.display = 'inline-block';
    btn.dataset.enabled = enabled ? '1' : '0';
    btn.textContent = `Autostart: ${enabled ? 'ON' : 'OFF'}`;
    btn.style.color = enabled ? 'var(--success)' : 'var(--warning)';
    btn.title = 'Click to toggle TV boot autostart';
}

async function fetchStatus() {
    try {
        const res = await fetch('/api/status');
        if (!res.ok) return;
        const st = await res.json();
        const verEl = document.getElementById('header-app-version');
        if (verEl && st.version) {
            verEl.textContent = 'v' + st.version;
            verEl.style.display = 'inline-block';
        }
        renderAutostartBadge(st.autostartEnabled !== false);
        const stopBtn = document.getElementById('header-stop-service-btn');
        if (stopBtn) stopBtn.style.display = 'inline-block';
        if (st.previousRun === 'crashed') {
            const recoveryKey = `${st.previousRun || ''}|${st.previousLast || ''}`;
            let dismissedLocal = false;
            try {
                dismissedLocal = localStorage.getItem('spm_dismissed_recovery') === recoveryKey;
            } catch {}
            if (!st.recoveryDismissed && !dismissedLocal) {
                const banner = document.getElementById('recovery-banner');
                const bannerText = document.getElementById('recovery-banner-text');
                if (banner && bannerText) {
                    banner.dataset.recoveryKey = recoveryKey;
                    bannerText.textContent = `⚠️ Previous session ended unexpectedly (crashed${st.previousLast ? ': ' + st.previousLast : ''}).`;
                    banner.style.display = 'flex';
                }
            }
        }
    } catch {}
}

const btnDismissRecovery = document.getElementById('btn-dismiss-recovery');
if (btnDismissRecovery) {
    btnDismissRecovery.addEventListener('click', async () => {
        const banner = document.getElementById('recovery-banner');
        const recoveryKey = banner ? (banner.dataset.recoveryKey || '') : '';
        if (banner) banner.style.display = 'none';
        try {
            if (recoveryKey) localStorage.setItem('spm_dismissed_recovery', recoveryKey);
        } catch {}
        try {
            await fetch('/api/recovery/dismiss', {
                method: 'POST',
                headers: { 'Content-Type': 'application/json' },
                body: '{}'
            });
        } catch {}
    });
}

const autoBtn = document.getElementById('header-autostart-btn');
if (autoBtn) {
    autoBtn.addEventListener('click', async () => {
        const next = autoBtn.dataset.enabled !== '1';
        try {
            const res = await fetch('/api/autostart', {
                method: 'POST',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify({ enabled: next })
            });
            if (!res.ok) return;
            const d = await res.json();
            renderAutostartBadge(d.enabled !== false);
        } catch {}
    });
}

const stopServiceBtn = document.getElementById('header-stop-service-btn');
const stopServiceModal = document.getElementById('stop-service-modal');
const btnCloseStopService = document.getElementById('btn-close-stop-service');
const btnCancelStopService = document.getElementById('btn-cancel-stop-service');
const btnConfirmStopService = document.getElementById('btn-confirm-stop-service');

function closeStopServiceModal() {
    if (stopServiceModal) stopServiceModal.style.display = 'none';
}

if (stopServiceBtn && stopServiceModal) {
    stopServiceBtn.addEventListener('click', () => {
        if (btnConfirmStopService) {
            btnConfirmStopService.disabled = false;
            btnConfirmStopService.textContent = '⏹ Stop Service';
        }
        stopServiceModal.style.display = 'flex';
    });
}
if (btnCloseStopService) btnCloseStopService.addEventListener('click', closeStopServiceModal);
if (btnCancelStopService) btnCancelStopService.addEventListener('click', closeStopServiceModal);
if (stopServiceModal) {
    stopServiceModal.addEventListener('click', (e) => { if (e.target === stopServiceModal) closeStopServiceModal(); });
    document.addEventListener('keydown', (e) => {
        if (e.key === 'Escape' && stopServiceModal.style.display !== 'none') closeStopServiceModal();
    });
}
if (btnConfirmStopService) {
    btnConfirmStopService.addEventListener('click', async () => {
        btnConfirmStopService.disabled = true;
        btnConfirmStopService.textContent = 'Stopping...';
        try {
            const res = await fetch('/api/service/stop', {
                method: 'POST',
                headers: { 'Content-Type': 'application/json' },
                body: '{}'
            });
            if (!res.ok) throw new Error('HTTP ' + res.status);
            if (typeof logEventSource !== 'undefined' && logEventSource) {
                try { logEventSource.close(); } catch {}
                logEventSource = null;
            }
            if (metricsIntervalId !== null) {
                clearInterval(metricsIntervalId);
                metricsIntervalId = null;
            }
            if (stopServiceBtn) {
                stopServiceBtn.disabled = true;
                stopServiceBtn.textContent = 'Stopped';
            }
            const metricsEl = document.getElementById('header-live-metrics');
            if (metricsEl) {
                metricsEl.innerHTML = '<span class="metric-chip" style="color:var(--warning);border-color:rgba(245,158,11,0.35);background:rgba(245,158,11,0.1);">Service stopped</span>';
                metricsEl.style.display = 'inline-flex';
            }
            closeStopServiceModal();
            if (typeof logToTerminal === 'function') {
                logToTerminal('[Service] Stop signal sent. Reopen Tizen SPM Kit on TV to start again.');
            }
        } catch (err) {
            closeStopServiceModal();
            if (typeof logToTerminal === 'function') {
                logToTerminal(`[Service Error] Failed to stop service: ${err.message}`);
            }
        }
    });
}

function renderMetrics(m) {
    if (!m) return;
    const el = document.getElementById('header-live-metrics');
    if (el) {
        const cpuVal = m.cpuUsagePercent ? String(m.cpuUsagePercent).replace('%', '').trim() : '--';
        const ramPct = m.totalRamMb > 0 ? String(m.ramUsedPercent) : '--';
        const usedMb = m.totalRamMb > 0 ? String(m.usedRamMb) : '--';
        const totalMb = m.totalRamMb > 0 ? String(m.totalRamMb) : '--';
        el.innerHTML =
            `<span class="metric-chip metric-chip-cpu"><span class="metric-label">CPU</span> ${escapeHtml(cpuVal)}%</span>` +
            `<span class="metric-chip metric-chip-ram"><span class="metric-label">RAM</span> ${escapeHtml(ramPct)}% <span class="metric-detail">(${escapeHtml(usedMb)}/${escapeHtml(totalMb)} MB)</span></span>`;
        el.style.display = 'inline-flex';
    }
}

async function fetchMetrics() {
    if (document.hidden) return;
    try {
        const res = await fetch('/api/metrics');
        if (!res.ok) return;
        renderMetrics(await res.json());
    } catch {}
}

document.addEventListener('visibilitychange', () => {
    if (!document.hidden) fetchMetrics();
});

