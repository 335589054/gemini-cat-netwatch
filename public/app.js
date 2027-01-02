(() => {
  const $ = (id) => document.getElementById(id);

  let latestState = null;
  let configSynced = false;
  let lastBackendTheme = null;
  let logFilter = 'all';
  let lastSeenNotifySeq = null;
  let chartPoints = [];
  let hoveredIdx = -1;

  // Theme initialization & live synchronization with Desktop Pet
  function applyThemeLocal(themeVal) {
    const t = themeVal === 'light' ? 'light' : 'dark';
    document.documentElement.setAttribute('data-theme', t);
    localStorage.setItem('gnw_theme', t);
    $('btnTheme').textContent = t === 'dark' ? '🌙' : '☀️';
  }

  const savedTheme = localStorage.getItem('gnw_theme') || 'dark';
  applyThemeLocal(savedTheme);

  // Browser notification preference
  const browserNotifyPref = localStorage.getItem('gnw_browser_notify') === '1';
  $('cfgBrowserNotify').checked = browserNotifyPref;

  function showToast(msg) {
    const el = document.createElement('div');
    el.className = 'toast';
    el.textContent = msg;
    $('toastContainer').appendChild(el);
    setTimeout(() => {
      el.style.opacity = '0';
      el.style.transition = 'opacity 0.25s';
      setTimeout(() => el.remove(), 260);
    }, 2600);
  }

  async function apiPost(url, body) {
    const res = await fetch(url, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: body ? JSON.stringify(body) : '{}'
    });
    if (!res.ok) throw new Error('HTTP ' + res.status);
    return res.json();
  }

  async function fetchStatus() {
    try {
      const res = await fetch('/api/status', { cache: 'no-store' });
      if (!res.ok) throw new Error('HTTP ' + res.status);
      const data = await res.json();
      $('backendBanner').classList.add('hidden');
      latestState = data;
      render(data);
    } catch (err) {
      $('backendBanner').classList.remove('hidden');
      $('liveDot').className = 'pulse-dot down';
      $('liveText').textContent = '服务连接断开';
    }
  }

  function render(data) {
    const cfg = data.config || {};
    const probes = data.probes || {};
    const ipInfo = data.ipInfo || {};
    const netInfo = data.networkInfo || {};
    const sysMetrics = data.systemMetrics || {};
    const alertStats = data.alertStats || {};

    // Device CPU / GPU / RAM display
    if ($('sysCpuVal')) {
      $('sysCpuVal').textContent = typeof sysMetrics.cpuPercent === 'number' ? `${Math.round(sysMetrics.cpuPercent)}%` : '--%';
    }
    if ($('sysGpuVal')) {
      $('sysGpuVal').textContent = typeof sysMetrics.gpuPercent === 'number' ? `${Math.round(sysMetrics.gpuPercent)}%` : '--%';
      if (sysMetrics.gpuName) $('sysGpuVal').title = sysMetrics.gpuName;
    }
    if ($('sysRamVal')) {
      $('sysRamVal').textContent = typeof sysMetrics.ramPercent === 'number'
        ? `${Math.round(sysMetrics.ramPercent)}% (${sysMetrics.ramUsedGb ?? '--'}/${sysMetrics.ramTotalGb ?? '--'}G)`
        : '--%';
    }

    // Sync theme bidirectionally when changed from Desktop Pet or config.json
    if (cfg.theme && cfg.theme !== lastBackendTheme) {
      lastBackendTheme = cfg.theme;
      if (document.documentElement.getAttribute('data-theme') !== cfg.theme) {
        applyThemeLocal(cfg.theme);
      }
    }

    // Sync config form once (or when not actively editing)
    if (!configSynced) {
      syncConfigForm(cfg);
      configSynced = true;
    }

    // Topbar live status & countdown
    const liveDot = $('liveDot');
    const liveText = $('liveText');
    const bar = $('countdownBar');
    if (data.paused) {
      liveDot.className = 'pulse-dot paused';
      liveText.textContent = '已暂停监控';
      bar.style.width = '0%';
    } else if (data.checking) {
      liveDot.className = 'pulse-dot';
      liveText.textContent = '正在检测中...';
      bar.style.width = '100%';
    } else {
      const remMs = Math.max(0, data.nextCheckInMs || 0);
      const remSec = Math.ceil(remMs / 1000);
      const isRetrying = !!data.retrying;
      const totalMs = isRetrying
        ? Math.max(1000, cfg.timeoutMs || 5000)
        : Math.max(1000, (cfg.intervalSeconds || 15) * 1000);
      const pct = Math.min(100, Math.max(0, ((totalMs - remMs) / totalMs) * 100));
      liveDot.className = 'pulse-dot ' + (data.overallStatus === 'ok' ? 'ok' : (data.overallStatus === 'down' ? 'down' : 'warn'));
      liveText.textContent = isRetrying
        ? `重试确认中 · ${remSec}s 后重试`
        : `运行中 · ${remSec}s 后检测`;
      bar.style.width = `${pct}%`;
    }

    $('btnTogglePause').textContent = data.paused ? '继续监控' : '暂停';
    $('checkSpinner').className = data.checking ? 'btn-icon spin' : 'btn-icon';

    // Hero status card
    const heroCard = $('heroCard');
    const heroTitle = $('heroTitle');
    const heroDesc = $('heroDesc');
    const st = data.hasCompletedFirstCheck ? data.overallStatus : 'checking';
    heroCard.className = `card hero-status status-${st}`;

    const activeProf = data.activeProfile || { id: 'gemini', name: 'Gemini 服务', type: 'gemini', target: 'generativelanguage.googleapis.com' };
    const isGeminiMode = activeProf.type === 'gemini';
    const primaryProbe = isGeminiMode ? probes.geminiApi : (probes.activeTarget || probes.geminiApi);
    const webProbe = probes.geminiWeb;
    const pingProbe = probes.pingPrimary;
    const passInfo = data.passRateInfo || {};
    const timeoutVal = cfg.timeoutMs || 5000;

    // Render Multi-IP / Target Quick Switcher
    renderTargetProfiles(cfg.monitorProfiles || [], activeProf.id);

    // Update Hero & Box Position Status
    if ($('heroEyebrow')) {
      $('heroEyebrow').textContent = isGeminiMode
        ? 'GEMINI 环境状态'
        : `自定义检测目标 · ${String(activeProf.type || 'icmp').toUpperCase()} · ${activeProf.target || ''}`;
    }
    if ($('kpiPrimaryLabel')) {
      $('kpiPrimaryLabel').textContent = isGeminiMode ? 'Gemini API 延迟' : `${activeProf.name} 延迟`;
    }
    // Highlight current pet state row & keep offsets synced when not actively typing in them
    const curPetState = data.petState || 'float';
    document.querySelectorAll('#offsetTable .offset-row[data-state]').forEach((row) => {
      const isNow = row.dataset.state === curPetState;
      row.classList.toggle('is-current', isNow);
      const badge = row.querySelector('.state-now');
      if (badge) badge.classList.toggle('hidden', !isNow);
    });
    const activeEl = document.activeElement;
    if (!activeEl || !activeEl.closest('#offsetTable')) {
      syncOffsetInputs(cfg.petBubbleOffsets || {});
    }

    if (!data.hasCompletedFirstCheck) {
      heroTitle.textContent = '正在执行首次检测...';
      heroDesc.textContent = `正在探测 ${activeProf.name} (${activeProf.target}) 及网络路由...`;
      document.title = '检测中... | Gemini NetWatch';
    } else if (st === 'ok') {
      heroTitle.textContent = isGeminiMode ? 'Gemini 可正常访问' : `${activeProf.name} 可正常访问`;
      heroDesc.textContent = isGeminiMode
        ? `Gemini API 与 Web 均响应正常，Agent 网络环境健康（每 ${cfg.intervalSeconds}s 自动巡检）。`
        : `目标 ${activeProf.target} (${String(activeProf.type).toUpperCase()}) 响应正常，每 ${cfg.intervalSeconds}s 自动巡检。`;
      const ms = primaryProbe && primaryProbe.ok ? `${primaryProbe.latencyMs}ms` : 'OK';
      document.title = `🟢 ${ms} | ${activeProf.name}`;
    } else if (st === 'degraded') {
      if (passInfo.isFluctuating) {
        heroTitle.textContent = `${activeProf.name} 检测到轻微波动（重试中）`;
        const reasons = [];
        if (primaryProbe && !primaryProbe.ok) reasons.push(`${activeProf.name}: ${primaryProbe.error || primaryProbe.statusText}`);
        if (isGeminiMode && webProbe && !webProbe.ok) reasons.push(`Web: ${webProbe.error || webProbe.statusText}`);
        heroDesc.textContent = `${reasons.length ? reasons.join(' · ') + ' — ' : ''}近期通过率 ${passInfo.effectivePassRate ?? '--'}% 仍达到门槛 ${passInfo.minPassRatePercent ?? 60}%，暂不弹出告警；正跟随超时 (${timeoutVal}ms) 快速重试。`;
        document.title = `🟡 波动重试 | ${activeProf.name}`;
      } else {
        heroTitle.textContent = webProbe && webProbe.regionBlocked ? 'Gemini API 可达（Web 地区受限）' : 'Gemini 部分链路异常';
        heroDesc.textContent = webProbe && webProbe.regionBlocked
          ? `Gemini API 正常 (${primaryProbe ? primaryProbe.latencyMs : '--'}ms)，但当前节点 IP 地区访问 Gemini Web 受限。`
          : 'Gemini API 可达，但 Gemini Web 或 Google 204 响应异常，建议关注节点稳定性。';
        document.title = '🟡 部分异常 | Gemini NetWatch';
      }
    } else {
      heroTitle.textContent = `${activeProf.name} 无法访问！`;
      const reasons = [];
      if (primaryProbe && !primaryProbe.ok) reasons.push(`${activeProf.name}: ${primaryProbe.error || primaryProbe.statusText}`);
      if (isGeminiMode && webProbe && !webProbe.ok) reasons.push(`Web: ${webProbe.error || webProbe.statusText}`);
      if (isGeminiMode && webProbe && webProbe.regionBlocked) reasons.push('Web: 节点地区不支持');
      heroDesc.textContent = (reasons.length ? reasons.join(' · ') : '目标节点不可达') + ` — 近期通过率 ${passInfo.effectivePassRate ?? 0}% 低于门槛 ${passInfo.minPassRatePercent ?? 60}%，正跟随超时 (${timeoutVal}ms) 持续重试（不重复提醒），恢复后将弹出通知。`;
      document.title = `🔴 无法访问 | ${activeProf.name}`;
    }

    $('lastCheckAt').textContent = data.lastCheckAt || '--:--:--';
    $('kpiApiMs').textContent = primaryProbe ? (primaryProbe.ok ? `${primaryProbe.latencyMs} ms` : '失败') : '--';
    $('kpiPingMs').textContent = pingProbe ? (pingProbe.ok ? `${pingProbe.latencyMs} ms` : '超时') : '--';
    if (passInfo.windowSamples > 0) {
      $('kpiRecentRate').textContent = `${passInfo.effectivePassRate}% / ${passInfo.minPassRatePercent}%`;
      $('kpiRecentRate').title = `最近 ${passInfo.windowSamples}/${passInfo.windowSize} 次样本中成功 ${passInfo.windowOk} 次、失败 ${passInfo.windowFail} 次`;
    } else {
      $('kpiRecentRate').textContent = `-- / ${cfg.minPassRatePercent ?? 60}%`;
    }
    $('kpiUptime').textContent = data.totalChecks > 0
      ? `${data.uptimePercent}% · 告警 ${alertStats.totalAlerts || 0}`
      : `-- · 告警 ${alertStats.totalAlerts || 0}`;
    $('kpiUptime').title = `本会话共检测 ${data.totalChecks || 0} 次，通过 ${data.geminiOkChecks || 0} 次，当前连续失败 ${data.consecutiveFailures || 0} 次`;

    // Trigger optional browser notification when backend fires a down or recovery notification
    const notifySeq = alertStats.notifySeq || 0;
    if (lastSeenNotifySeq !== null && notifySeq > lastSeenNotifySeq) {
      if ($('cfgBrowserNotify').checked && 'Notification' in window && Notification.permission === 'granted') {
        new Notification(alertStats.lastNotifyTitle || 'Gemini NetWatch 提醒', {
          body: alertStats.lastAlertMessage || '请检查网络或代理设置',
          icon: '/favicon.svg'
        });
      }
    }
    lastSeenNotifySeq = notifySeq;

    // Current IP Card
    if (ipInfo.ip) {
      $('publicIp').textContent = ipInfo.ip;
      if (ipInfo.countryCode) {
        $('countryChip').textContent = ipInfo.countryCode;
        $('countryChip').classList.remove('hidden');
      } else {
        $('countryChip').classList.add('hidden');
      }
      const locParts = [];
      if (ipInfo.country) locParts.push(ipInfo.country);
      if (ipInfo.region && ipInfo.region !== ipInfo.country) locParts.push(ipInfo.region);
      if (ipInfo.city && ipInfo.city !== ipInfo.region) locParts.push(ipInfo.city);
      const org = ipInfo.isp || ipInfo.org || '';
      if (org) locParts.push(org);
      if (ipInfo.asn && !org.includes(ipInfo.asn)) locParts.push(ipInfo.asn);
      const srcNote = ipInfo.updatedAt ? ` · 更新于 ${ipInfo.updatedAt}` : '';
      $('ipLocation').textContent = (locParts.length ? locParts.join(' · ') : '已获取公网出口 IP') + srcNote;
    } else {
      $('publicIp').textContent = ipInfo.error ? '获取失败' : '获取中...';
      $('countryChip').classList.add('hidden');
      $('ipLocation').textContent = ipInfo.error || '正在查询出口 IP...';
    }

    if (ipInfo.changed && ipInfo.previousIp && ipInfo.ip && ipInfo.previousIp !== ipInfo.ip) {
      $('ipChangedPill').classList.remove('hidden');
      $('ipChangeDiff').textContent = `${ipInfo.previousIp} → ${ipInfo.ip}`;
    } else {
      $('ipChangedPill').classList.add('hidden');
    }

    // Route & Proxy info
    const proxyMap = {
      registry: '来自 Windows 系统代理',
      registry_pac: '来自系统 PAC 自动脚本',
      env: '来自系统环境变量',
      custom: '使用自定义代理',
      direct: netInfo.tunDetected ? '未启用 HTTP 代理（TUN 接管）' : '直连模式（无 HTTP 代理）'
    };
    $('effectiveProxy').textContent = netInfo.effectiveProxy || (netInfo.tunDetected ? '直连 / TUN 模式' : '直连');
    $('proxySourceText').textContent = netInfo.proxyNotice || proxyMap[netInfo.proxySource] || netInfo.proxySource;

    const localIps = netInfo.localIps || [];
    $('localIp').textContent = localIps.length ? localIps[0] : '--';
    $('localIp').title = (netInfo.activeAdapters || []).join('\n');
    $('tunStatusText').textContent = netInfo.tunDetected
      ? `检测到 VPN/TUN 虚拟网卡 (${localIps.length} 个接口)`
      : (localIps.length > 1 ? `共 ${localIps.length} 个活跃 IPv4 接口` : '常规物理/无线网卡');

    // Individual Probe Cards (dynamically reflect active target on primary card)
    if ($('name-geminiApi')) {
      $('name-geminiApi').textContent = isGeminiMode ? 'Gemini API' : activeProf.name;
    }
    renderProbeCard('geminiApi', primaryProbe, activeProf.target);
    renderProbeCard('geminiWeb', probes.geminiWeb);
    renderProbeCard('google204', probes.google204);
    renderProbeCard('pingPrimary', probes.pingPrimary, cfg.pingHost);
    renderProbeCard('pingSecondary', probes.pingSecondary, cfg.secondaryPingHost);

    // Chart
    chartPoints = data.history || [];
    drawChart();

    // Logs
    renderLogs(data.events || []);
  }

  function renderProbeCard(key, probe, fallbackTarget) {
    const card = document.querySelector(`.probe-card[data-key="${key}"]`);
    const tag = $(`tag-${key}`);
    const msEl = $(`ms-${key}`);
    const detailEl = $(`detail-${key}`);
    const targetEl = $(`target-${key}`);
    if (targetEl && (probe?.target || fallbackTarget)) {
      targetEl.textContent = probe?.target || fallbackTarget;
    }
    if (!probe) return;

    card.classList.remove('probe-ok', 'probe-warn', 'probe-down');
    if (probe.ok && !probe.regionBlocked) {
      card.classList.add('probe-ok');
      tag.className = 'status-tag tag-ok';
      tag.textContent = '正常';
      msEl.textContent = `${probe.latencyMs} ms`;
      detailEl.textContent = `${probe.statusText || '可达'} · ${probe.checkedAt || ''}`;
    } else if (probe.regionBlocked) {
      card.classList.add('probe-warn');
      tag.className = 'status-tag tag-warn';
      tag.textContent = '地区受限';
      msEl.textContent = `${probe.latencyMs} ms`;
      detailEl.textContent = probe.error || '节点地区不支持';
    } else {
      card.classList.add('probe-down');
      tag.className = 'status-tag tag-down';
      tag.textContent = '不可达';
      msEl.textContent = probe.latencyMs > 0 ? `${probe.latencyMs} ms` : '超时';
      detailEl.textContent = probe.error || probe.statusText || '连接失败';
      detailEl.title = detailEl.textContent;
    }
  }

  function renderLogs(events) {
    const list = $('logList');
    const filtered = events.filter((ev) => {
      if (logFilter === 'error') return ev.level === 'error' || ev.level === 'warn' || ev.level === 'alert';
      if (logFilter === 'alert') return ev.category === 'alert' || ev.category === 'ip';
      return true;
    });

    if (!filtered.length) {
      list.innerHTML = '<div class="log-empty">当前筛选条件下暂无记录</div>';
      return;
    }

    const badgeText = { ok: '正常', warn: '警告', error: '异常', alert: '告警', info: '系统' };
    list.innerHTML = filtered.slice(0, 80).map((ev) => `
      <div class="log-row lvl-${escapeHtml(ev.level)}">
        <span class="log-time mono">${escapeHtml(ev.time)}</span>
        <span class="log-badge badge-${escapeHtml(ev.level)}">${badgeText[ev.level] || ev.level}</span>
        <div>
          <div class="log-msg">${escapeHtml(ev.message)}</div>
          ${ev.detail ? `<div class="log-detail">${escapeHtml(ev.detail)}</div>` : ''}
        </div>
      </div>
    `).join('');
  }

  let lastRenderedProfileSig = '';
  function renderTargetProfiles(profiles, activeId) {
    const container = $('targetProfileChips');
    if (!container) return;
    const sig = activeId + '|' + profiles.map((p) => `${p.id}:${p.name}:${p.target}:${p.type}`).join(';');
    if (sig === lastRenderedProfileSig) return;
    lastRenderedProfileSig = sig;

    container.innerHTML = profiles.map((p) => {
      const isAct = p.id === activeId;
      const canDel = p.id !== 'gemini';
      const badge = p.type === 'gemini' ? 'GEMINI' : String(p.type || 'icmp').toUpperCase();
      return `
        <div class="target-chip ${isAct ? 'active' : ''}" data-profile-id="${escapeHtml(p.id)}" title="${escapeHtml(p.target)} (${badge})">
          <span class="target-chip-name">${escapeHtml(p.name)}</span>
          <span class="target-chip-type mono">${badge}</span>
          ${canDel ? `<button type="button" class="target-chip-del" data-del-id="${escapeHtml(p.id)}" title="删除此自定义目标">×</button>` : ''}
        </div>
      `;
    }).join('');
  }

  function escapeHtml(str) {
    return String(str || '')
      .replace(/&/g, '&amp;')
      .replace(/</g, '&lt;')
      .replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;');
  }

  // Config sync & submission
  function syncConfigForm(cfg) {
    $('cfgInterval').value = cfg.intervalSeconds ?? 15;
    $('cfgTimeout').value = cfg.timeoutMs ?? 5000;
    $('cfgPingHost').value = cfg.pingHost ?? '8.8.8.8';
    $('cfgSecondaryPingHost').value = cfg.secondaryPingHost ?? '1.1.1.1';
    $('cfgProxyMode').value = cfg.proxyMode ?? 'auto';
    $('cfgCustomProxy').value = cfg.customProxy ?? '';
    $('cfgGeminiRule').value = cfg.geminiRule ?? 'api_only';
    const rawMode = cfg.notifyMode ?? 'pet';
    const mappedMode = (rawMode === 'popup' || rawMode === 'toast') ? 'pet' : (rawMode === 'both' ? 'pet_toast' : rawMode);
    $('cfgNotifyMode').value = ['pet', 'pet_toast', 'toast_only'].includes(mappedMode) ? mappedMode : 'pet';
    $('cfgMinPassRate').value = cfg.minPassRatePercent ?? 60;
    $('cfgPassRateWindow').value = cfg.passRateWindow ?? 5;
    $('cfgNotifyEnabled').checked = cfg.notifyEnabled !== false;
    $('cfgNotifyRecovery').checked = cfg.notifyOnRecovery !== false;
    $('cfgNotifyIpChange').checked = !!cfg.notifyOnIpChange;
    $('cfgSoundEnabled').checked = cfg.soundEnabled !== false;

    // Desktop Pet & Persistent Bubble settings
    $('cfgPetEnabled').checked = cfg.petEnabled !== false;
    $('cfgPetBubbleEnabled').checked = cfg.petBubbleEnabled !== false;
    $('cfgPetBubbleMinimal').checked = !!cfg.petBubbleMinimalMode;
    $('cfgPetAlwaysOnTop').checked = cfg.petAlwaysOnTop !== false;
    $('cfgPetEdgeCling').checked = cfg.petEdgeCling !== false;
    $('cfgPetAutoRoam').checked = cfg.petAutoRoam !== false;
    $('cfgPetClickSound').checked = cfg.petClickSoundEnabled !== false;
    $('cfgAutoStart').checked = !!cfg.autoStartEnabled;
    $('cfgShowCpu').checked = cfg.petBubbleShowCpu !== false;
    $('cfgShowGpu').checked = cfg.petBubbleShowGpu !== false;
    $('cfgShowRam').checked = !!cfg.petBubbleShowRam;
    $('cfgShowGemini').checked = cfg.petBubbleShowGemini !== false;
    $('cfgShowApiMs').checked = cfg.petBubbleShowApiMs !== false;
    $('cfgShowPingMs').checked = !!cfg.petBubbleShowPingMs;
    $('cfgShowIp').checked = !!cfg.petBubbleShowIp;
    $('cfgShowPassRate').checked = !!cfg.petBubbleShowPassRate;
    const scaleVal = typeof cfg.petScale === 'number' ? cfg.petScale : 1.0;
    $('cfgPetScale').value = String(scaleVal);
    $('petScaleVal').textContent = `${Math.round(scaleVal * 100)}%`;
    const petOp = typeof cfg.petOpacity === 'number' ? cfg.petOpacity : 1.0;
    $('cfgPetOpacity').value = String(petOp);
    $('petOpacityVal').textContent = `${Math.round(petOp * 100)}%`;
    const bubOp = typeof cfg.petBubbleOpacity === 'number' ? cfg.petBubbleOpacity : 0.94;
    $('cfgBubbleOpacity').value = String(bubOp);
    $('bubbleOpacityVal').textContent = `${Math.round(bubOp * 100)}%`;
    syncOffsetInputs(cfg.petBubbleOffsets || {});

    updatePresetHighlight();
    updatePassRatePreview();
    updateProxyFieldVisibility();
    updateBubbleItemsState();
  }

  const OFFSET_STATES = ['top', 'bottom', 'left', 'right', 'float'];
  function syncOffsetInputs(offsets) {
    const map = offsets || {};
    for (const st of OFFSET_STATES) {
      const ex = $(`off-${st}-x`);
      const ey = $(`off-${st}-y`);
      if (!ex || !ey) continue;
      const entry = map[st];
      if (entry && typeof entry.dx === 'number' && typeof entry.dy === 'number') {
        ex.value = String(entry.dx);
        ey.value = String(entry.dy);
      } else {
        ex.value = '';
        ey.value = '';
      }
    }
  }

  function collectOffsetInputs() {
    const out = {};
    for (const st of OFFSET_STATES) {
      const ex = $(`off-${st}-x`);
      const ey = $(`off-${st}-y`);
      if (!ex || !ey) continue;
      const sx = ex.value.trim();
      const sy = ey.value.trim();
      if (sx !== '' && sy !== '') {
        const dx = parseInt(sx, 10);
        const dy = parseInt(sy, 10);
        if (!Number.isNaN(dx) && !Number.isNaN(dy)) {
          out[st] = { dx, dy };
        }
      }
    }
    return out;
  }

  function updateBubbleItemsState() {
    const enabled = $('cfgPetBubbleEnabled').checked;
    const grid = $('bubbleItemsGrid');
    if (grid) {
      grid.style.opacity = enabled ? '1' : '0.45';
    }
  }

  function updatePresetHighlight() {
    const val = String($('cfgInterval').value);
    document.querySelectorAll('.preset-chips .chip[data-interval]').forEach((btn) => {
      btn.classList.toggle('active', btn.dataset.interval === val);
    });
    const rateVal = String($('cfgMinPassRate').value);
    document.querySelectorAll('#passRatePresets .chip[data-rate]').forEach((btn) => {
      btn.classList.toggle('active', btn.dataset.rate === rateVal);
    });
  }

  function updatePassRatePreview() {
    const rate = Math.min(100, Math.max(0, parseInt($('cfgMinPassRate').value, 10) || 0));
    const win = Math.min(50, Math.max(1, parseInt($('cfgPassRateWindow').value, 10) || 5));
    const timeout = Math.min(60000, Math.max(1000, parseInt($('cfgTimeout').value, 10) || 5000));
    const el = $('passRateRulePreview');
    if (rate <= 0) {
      el.textContent = `当前规则：通过率门槛为 0%（不因波动触发不可访问告警）；失败后跟随超时 ${timeout}ms 自动重试。`;
      return;
    }
    const maxFails = Math.floor(win * (100 - rate) / 100);
    const triggerFails = maxFails + 1;
    el.textContent = `当前规则：最近 ${win} 次中最多容忍 ${maxFails} 次波动失败，累计 ${triggerFails} 次失败（通过率 < ${rate}%）才触发系统告警；失败后自动跟随超时 (${timeout}ms) 重试且不重复提醒，恢复后弹出通知。`;
  }

  function updateProxyFieldVisibility() {
    const isCustom = $('cfgProxyMode').value === 'custom';
    $('cfgCustomProxy').disabled = !isCustom;
    $('customProxyField').style.opacity = isCustom ? '1' : '0.55';
  }

  // HiDPI Canvas Chart
  function drawChart() {
    const canvas = $('latencyChart');
    const wrap = canvas.parentElement;
    const dpr = window.devicePixelRatio || 1;
    const w = wrap.clientWidth;
    const h = wrap.clientHeight;
    if (w <= 0 || h <= 0) return;

    if (canvas.width !== Math.floor(w * dpr) || canvas.height !== Math.floor(h * dpr)) {
      canvas.width = Math.floor(w * dpr);
      canvas.height = Math.floor(h * dpr);
    }

    const ctx = canvas.getContext('2d');
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    ctx.clearRect(0, 0, w, h);

    const isLight = document.documentElement.getAttribute('data-theme') === 'light';
    const gridColor = isLight ? 'rgba(15, 23, 42, 0.08)' : 'rgba(148, 163, 184, 0.12)';
    const textColor = isLight ? '#64748b' : '#94a3b8';

    const pad = { top: 14, right: 16, bottom: 26, left: 48 };
    const cw = w - pad.left - pad.right;
    const ch = h - pad.top - pad.bottom;

    if (!chartPoints.length) {
      ctx.fillStyle = textColor;
      ctx.font = '13px "Segoe UI", sans-serif';
      ctx.textAlign = 'center';
      ctx.fillText('等待检测数据以绘制实时延迟曲线...', w / 2, h / 2);
      return;
    }

    let maxMs = 150;
    for (const p of chartPoints) {
      if (p.apiMs > maxMs) maxMs = p.apiMs;
      if (p.webMs > maxMs) maxMs = p.webMs;
      if (p.pingMs > maxMs) maxMs = p.pingMs;
    }
    maxMs = Math.ceil((maxMs * 1.15) / 50) * 50;

    // Horizontal grid
    ctx.font = '11px Consolas, monospace';
    ctx.textAlign = 'right';
    ctx.textBaseline = 'middle';
    const steps = 4;
    for (let i = 0; i <= steps; i++) {
      const val = Math.round((maxMs / steps) * i);
      const y = pad.top + ch - (i / steps) * ch;
      ctx.strokeStyle = gridColor;
      ctx.lineWidth = 1;
      ctx.beginPath();
      ctx.moveTo(pad.left, y);
      ctx.lineTo(w - pad.right, y);
      ctx.stroke();

      ctx.fillStyle = textColor;
      ctx.fillText(`${val}ms`, pad.left - 8, y);
    }

    const n = chartPoints.length;
    const xAt = (idx) => (n === 1 ? pad.left + cw / 2 : pad.left + (idx / (n - 1)) * cw);
    const yAt = (ms) => pad.top + ch - Math.min(1, Math.max(0, ms / maxMs)) * ch;

    // Failure red bands
    for (let i = 0; i < n; i++) {
      if (!chartPoints[i].geminiOk) {
        const x = xAt(i);
        ctx.fillStyle = 'rgba(239, 68, 68, 0.18)';
        const bw = Math.max(4, cw / Math.max(n, 20));
        ctx.fillRect(x - bw / 2, pad.top, bw, ch);
      }
    }

    function drawSeries(getter, color, dashed, fillArea) {
      ctx.save();
      ctx.strokeStyle = color;
      ctx.lineWidth = dashed ? 1.6 : 2.2;
      if (dashed) ctx.setLineDash([4, 4]);

      let seg = [];
      const flushSeg = () => {
        if (!seg.length) return;
        if (fillArea && seg.length > 1) {
          const grad = ctx.createLinearGradient(0, pad.top, 0, pad.top + ch);
          grad.addColorStop(0, 'rgba(16, 185, 129, 0.24)');
          grad.addColorStop(1, 'rgba(16, 185, 129, 0.0)');
          ctx.fillStyle = grad;
          ctx.beginPath();
          ctx.moveTo(seg[0].x, pad.top + ch);
          for (const pt of seg) ctx.lineTo(pt.x, pt.y);
          ctx.lineTo(seg[seg.length - 1].x, pad.top + ch);
          ctx.closePath();
          ctx.fill();
        }
        ctx.beginPath();
        for (let k = 0; k < seg.length; k++) {
          if (k === 0) ctx.moveTo(seg[k].x, seg[k].y);
          else ctx.lineTo(seg[k].x, seg[k].y);
        }
        ctx.stroke();

        if (seg.length === 1) {
          ctx.fillStyle = color;
          ctx.beginPath();
          ctx.arc(seg[0].x, seg[0].y, 3.5, 0, Math.PI * 2);
          ctx.fill();
        }
        seg = [];
      };

      for (let i = 0; i < n; i++) {
        const v = getter(chartPoints[i]);
        if (v >= 0) {
          seg.push({ x: xAt(i), y: yAt(v) });
        } else {
          flushSeg();
        }
      }
      flushSeg();
      ctx.restore();
    }

    drawSeries((p) => p.pingMs, '#f59e0b', true, false);
    drawSeries((p) => p.webMs, '#38bdf8', false, false);
    drawSeries((p) => p.apiMs, '#10b981', false, true);

    // Failure markers on bottom axis
    for (let i = 0; i < n; i++) {
      if (!chartPoints[i].geminiOk) {
        const x = xAt(i);
        ctx.fillStyle = '#ef4444';
        ctx.beginPath();
        ctx.arc(x, pad.top + 8, 3.5, 0, Math.PI * 2);
        ctx.fill();
      }
    }

    // X-axis time labels
    ctx.fillStyle = textColor;
    ctx.font = '11px Consolas, monospace';
    ctx.textAlign = 'center';
    ctx.textBaseline = 'top';
    const labelCount = Math.min(6, n);
    if (labelCount === 1) {
      ctx.fillText(chartPoints[0].t, xAt(0), pad.top + ch + 7);
    } else {
      for (let i = 0; i < labelCount; i++) {
        const idx = Math.round((i / (labelCount - 1)) * (n - 1));
        ctx.fillText(chartPoints[idx].t, xAt(idx), pad.top + ch + 7);
      }
    }

    // Hover indicator
    if (hoveredIdx >= 0 && hoveredIdx < n) {
      const x = xAt(hoveredIdx);
      ctx.strokeStyle = isLight ? 'rgba(15, 23, 42, 0.3)' : 'rgba(248, 250, 252, 0.35)';
      ctx.lineWidth = 1;
      ctx.beginPath();
      ctx.moveTo(x, pad.top);
      ctx.lineTo(x, pad.top + ch);
      ctx.stroke();
    }
  }

  // Chart mouse interaction
  const chartCanvas = $('latencyChart');
  chartCanvas.addEventListener('mousemove', (e) => {
    if (!chartPoints.length) return;
    const rect = chartCanvas.getBoundingClientRect();
    const padLeft = 48;
    const padRight = 16;
    const cw = rect.width - padLeft - padRight;
    const relX = e.clientX - rect.left - padLeft;
    const ratio = Math.min(1, Math.max(0, relX / Math.max(1, cw)));
    const idx = chartPoints.length === 1 ? 0 : Math.round(ratio * (chartPoints.length - 1));
    hoveredIdx = idx;
    drawChart();

    const p = chartPoints[idx];
    const tip = $('chartTooltip');
    tip.classList.remove('hidden');
    const primaryTitle = p.targetName ? `${p.targetName}` : 'Gemini API';
    tip.innerHTML = `
      <div style="font-weight:700;margin-bottom:4px;">${escapeHtml(p.t)} · ${p.geminiOk ? '<span style="color:#10b981">正常</span>' : '<span style="color:#ef4444">异常</span>'}</div>
      <div>${escapeHtml(primaryTitle)}: <span class="mono">${p.apiMs >= 0 ? p.apiMs + ' ms' : '失败'}</span></div>
      ${p.webMs >= 0 ? `<div>Gemini Web: <span class="mono">${p.webMs} ms</span></div>` : ''}
      <div>ICMP Ping: <span class="mono">${p.pingMs >= 0 ? p.pingMs + ' ms' : '超时'}</span></div>
      ${p.ip ? `<div style="margin-top:3px;color:#94a3b8;">IP: <span class="mono">${escapeHtml(p.ip)}</span></div>` : ''}
      ${p.summary ? `<div style="margin-top:3px;color:#cbd5e1;font-size:0.72rem;">${escapeHtml(p.summary)}</div>` : ''}
    `;

    const leftPos = Math.min(rect.width - 210, Math.max(8, e.clientX - rect.left + 14));
    tip.style.left = `${leftPos}px`;
    tip.style.top = '10px';
  });

  chartCanvas.addEventListener('mouseleave', () => {
    hoveredIdx = -1;
    $('chartTooltip').classList.add('hidden');
    drawChart();
  });

  window.addEventListener('resize', drawChart);

  // Event listeners
  $('btnCheckNow').addEventListener('click', async () => {
    try {
      await apiPost('/api/check-now');
      showToast('已触发立即检测');
      setTimeout(fetchStatus, 250);
    } catch {
      showToast('触发检测失败');
    }
  });

  $('btnRefreshIp').addEventListener('click', async () => {
    try {
      await apiPost('/api/refresh-ip');
      showToast('正在刷新出口 IP...');
      setTimeout(fetchStatus, 500);
    } catch {
      showToast('刷新 IP 失败');
    }
  });

  $('btnCopyIp').addEventListener('click', async () => {
    const ip = latestState?.ipInfo?.ip;
    if (!ip) {
      showToast('暂无可复制的 IP');
      return;
    }
    try {
      await navigator.clipboard.writeText(ip);
      showToast(`已复制 IP: ${ip}`);
    } catch {
      showToast(`当前 IP: ${ip}`);
    }
  });

  $('btnTogglePause').addEventListener('click', async () => {
    try {
      const res = await apiPost('/api/toggle-pause');
      showToast(res.paused ? '已暂停定时检测' : '已恢复定时检测');
      fetchStatus();
    } catch {
      showToast('操作失败');
    }
  });

  $('btnTestNotify').addEventListener('click', async () => {
    try {
      await apiPost('/api/test-notify');
      showToast('已触发 Gemini 猫猫哈气告警，请查看桌宠对话框！');
      if ($('cfgBrowserNotify').checked && 'Notification' in window && Notification.permission === 'granted') {
        new Notification('Gemini 猫猫告警测试', { body: '浏览器桌面通知同样工作正常！' });
      }
      setTimeout(fetchStatus, 300);
    } catch {
      showToast('发送测试提醒失败');
    }
  });

  $('btnClearHistory').addEventListener('click', async () => {
    try {
      await apiPost('/api/clear-history');
      showToast('已清空历史记录');
      fetchStatus();
    } catch {
      showToast('清空失败');
    }
  });

  $('btnTheme').addEventListener('click', async () => {
    const next = document.documentElement.getAttribute('data-theme') === 'dark' ? 'light' : 'dark';
    lastBackendTheme = next;
    applyThemeLocal(next);
    drawChart();
    try {
      await apiPost('/api/config', { theme: next });
      showToast(next === 'light' ? '已切换日间模式（已同步至猫猫桌宠）' : '已切换夜间模式（已同步至猫猫桌宠）');
    } catch {}
  });

  document.querySelectorAll('.preset-chips .chip[data-interval]').forEach((btn) => {
    btn.addEventListener('click', () => {
      $('cfgInterval').value = btn.dataset.interval;
      updatePresetHighlight();
    });
  });

  document.querySelectorAll('#passRatePresets .chip[data-rate]').forEach((btn) => {
    btn.addEventListener('click', () => {
      $('cfgMinPassRate').value = btn.dataset.rate;
      updatePresetHighlight();
      updatePassRatePreview();
    });
  });

  $('cfgInterval').addEventListener('input', updatePresetHighlight);
  $('cfgMinPassRate').addEventListener('input', () => { updatePresetHighlight(); updatePassRatePreview(); });
  $('cfgPassRateWindow').addEventListener('input', updatePassRatePreview);
  $('cfgTimeout').addEventListener('input', updatePassRatePreview);
  $('cfgProxyMode').addEventListener('change', updateProxyFieldVisibility);
  $('cfgPetBubbleEnabled').addEventListener('change', updateBubbleItemsState);
  $('cfgPetScale').addEventListener('input', () => {
    $('petScaleVal').textContent = `${Math.round(parseFloat($('cfgPetScale').value) * 100)}%`;
  });
  $('cfgPetOpacity').addEventListener('input', () => {
    $('petOpacityVal').textContent = `${Math.round(parseFloat($('cfgPetOpacity').value) * 100)}%`;
  });
  $('cfgBubbleOpacity').addEventListener('input', () => {
    $('bubbleOpacityVal').textContent = `${Math.round(parseFloat($('cfgBubbleOpacity').value) * 100)}%`;
  });

  $('cfgBrowserNotify').addEventListener('change', async (e) => {
    if (e.target.checked && 'Notification' in window) {
      if (Notification.permission === 'default') {
        const perm = await Notification.requestPermission();
        if (perm !== 'granted') {
          e.target.checked = false;
          showToast('浏览器通知权限未授予');
        }
      } else if (Notification.permission === 'denied') {
        e.target.checked = false;
        showToast('浏览器已禁止桌面通知，请在地址栏权限中开启');
      }
    }
    localStorage.setItem('gnw_browser_notify', e.target.checked ? '1' : '0');
  });

  $('configForm').addEventListener('submit', async (e) => {
    e.preventDefault();
    const payload = {
      intervalSeconds: parseInt($('cfgInterval').value, 10) || 15,
      timeoutMs: parseInt($('cfgTimeout').value, 10) || 5000,
      pingHost: $('cfgPingHost').value.trim() || '8.8.8.8',
      secondaryPingHost: $('cfgSecondaryPingHost').value.trim() || '1.1.1.1',
      proxyMode: $('cfgProxyMode').value,
      customProxy: $('cfgCustomProxy').value.trim(),
      geminiRule: $('cfgGeminiRule').value,
      notifyMode: $('cfgNotifyMode').value,
      minPassRatePercent: Number.isNaN(parseInt($('cfgMinPassRate').value, 10)) ? 60 : parseInt($('cfgMinPassRate').value, 10),
      passRateWindow: parseInt($('cfgPassRateWindow').value, 10) || 5,
      notifyEnabled: $('cfgNotifyEnabled').checked,
      notifyOnRecovery: $('cfgNotifyRecovery').checked,
      notifyOnIpChange: $('cfgNotifyIpChange').checked,
      soundEnabled: $('cfgSoundEnabled').checked,
      petEnabled: $('cfgPetEnabled').checked,
      petBubbleEnabled: $('cfgPetBubbleEnabled').checked,
      petBubbleMinimalMode: $('cfgPetBubbleMinimal').checked,
      petAlwaysOnTop: $('cfgPetAlwaysOnTop').checked,
      petEdgeCling: $('cfgPetEdgeCling').checked,
      petAutoRoam: $('cfgPetAutoRoam').checked,
      petClickSoundEnabled: $('cfgPetClickSound').checked,
      autoStartEnabled: $('cfgAutoStart').checked,
      petBubbleShowCpu: $('cfgShowCpu').checked,
      petBubbleShowGpu: $('cfgShowGpu').checked,
      petBubbleShowRam: $('cfgShowRam').checked,
      petBubbleShowGemini: $('cfgShowGemini').checked,
      petBubbleShowApiMs: $('cfgShowApiMs').checked,
      petBubbleShowPingMs: $('cfgShowPingMs').checked,
      petBubbleShowIp: $('cfgShowIp').checked,
      petBubbleShowPassRate: $('cfgShowPassRate').checked,
      petScale: parseFloat($('cfgPetScale').value) || 1.0,
      petOpacity: parseFloat($('cfgPetOpacity').value) || 1.0,
      petBubbleOpacity: parseFloat($('cfgBubbleOpacity').value) || 0.94,
      petBubbleOffsets: collectOffsetInputs(),
      theme: document.documentElement.getAttribute('data-theme') || 'dark'
    };

    try {
      const res = await apiPost('/api/config', payload);
      if (res.config) syncConfigForm(res.config);
      const badge = $('saveBadge');
      badge.classList.remove('hidden');
      setTimeout(() => badge.classList.add('hidden'), 2200);
      showToast('配置已保存并生效');
      setTimeout(fetchStatus, 300);
    } catch {
      showToast('保存配置失败');
    }
  });

  $('logFilters').addEventListener('click', (e) => {
    const btn = e.target.closest('.tab');
    if (!btn) return;
    logFilter = btn.dataset.filter;
    document.querySelectorAll('#logFilters .tab').forEach((t) => t.classList.toggle('active', t === btn));
    if (latestState) renderLogs(latestState.events || []);
  });

  // Multi-IP target switcher clicks (switch or delete)
  if ($('targetProfileChips')) {
    $('targetProfileChips').addEventListener('click', async (e) => {
      const delBtn = e.target.closest('.target-chip-del');
      if (delBtn) {
        e.stopPropagation();
        const delId = delBtn.dataset.delId;
        try {
          await apiPost('/api/profiles', { action: 'delete', id: delId });
          showToast('已删除检测目标');
          fetchStatus();
        } catch {
          showToast('删除目标失败');
        }
        return;
      }
      const chip = e.target.closest('.target-chip');
      if (!chip) return;
      const pid = chip.dataset.profileId;
      try {
        await apiPost('/api/switch-profile', { id: pid });
        showToast('已切换检测目标，正在重新探测...');
        setTimeout(fetchStatus, 250);
      } catch {
        showToast('切换目标失败');
      }
    });
  }

  if ($('btnAddQuickTarget')) {
    const addTarget = async () => {
      const target = ($('quickTargetInput').value || '').trim();
      if (!target) {
        showToast('请输入要监控的 IP、IP:端口 或网址');
        return;
      }
      const name = ($('quickTargetName').value || '').trim();
      const type = $('quickTargetType').value || 'auto';
      try {
        await apiPost('/api/switch-profile', { target, name, type, useProxy: 'inherit' });
        $('quickTargetInput').value = '';
        $('quickTargetName').value = '';
        showToast(`已添加并切换到 ${name || target}`);
        setTimeout(fetchStatus, 250);
      } catch {
        showToast('添加检测目标失败');
      }
    };
    $('btnAddQuickTarget').addEventListener('click', addTarget);
    $('quickTargetInput').addEventListener('keydown', (e) => {
      if (e.key === 'Enter') { e.preventDefault(); addTarget(); }
    });
  }

  if ($('btnResetBoxPos')) {
    $('btnResetBoxPos').addEventListener('click', async () => {
      try {
        const res = await apiPost('/api/reset-positions', { box: 'all', state: 'all' });
        if (res.config) syncOffsetInputs(res.config.petBubbleOffsets || {});
        showToast('已重置全部 5 种姿态为默认位置');
        fetchStatus();
      } catch {
        showToast('重置位置失败');
      }
    });
  }

  if ($('offsetTable')) {
    $('offsetTable').addEventListener('click', async (e) => {
      const btn = e.target.closest('.offset-clear');
      if (!btn) return;
      const st = btn.dataset.clearState;
      try {
        const res = await apiPost('/api/box-offsets', { box: 'bubble', state: st, reset: true });
        if (res.config) syncOffsetInputs(res.config.petBubbleOffsets || {});
        showToast('已恢复该姿态为默认相对位置');
        fetchStatus();
      } catch {
        showToast('恢复默认失败');
      }
    });
  }

  // Start polling loop (1s interval so countdown and status stay ultra-fresh)
  fetchStatus();
  setInterval(fetchStatus, 1000);
})();
