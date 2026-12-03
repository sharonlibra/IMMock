/* IMMock 管理界面 */
(function () {
  'use strict';

  var esc = window.MiniMarkdown.escapeHtml;
  var renderPreview = window.IMMockRender.preview;

  var KIND_LABELS = {
    text: '文本',
    markdown: 'Markdown',
    card: '卡片',
    interactive: '卡片',
    action_card: '卡片',
    oa: 'OA 消息',
    image: '图片',
    task: '任务',
    todo: '待办',
    textcard: '卡片',
    news: '图文',
    link: '链接'
  };

  var PLATFORM_LABELS = { feishu: '飞书', dingtalk: '钉钉', wecom: '企业微信' };

  var state = {
    platform: '',
    messages: [],
    counts: { all: 0, feishu: 0, dingtalk: 0, wecom: 0 },
    selectedId: null,
    search: '',
    settings: null,
    view: 'preview',
    lastTopId: 0,
    newIds: new Set(),
    listSignature: '',
    detailSignature: '',
    loading: false,
    tokensTimer: null,
    serverOk: true
  };

  var el = {};

  document.addEventListener('DOMContentLoaded', function () {
    cacheElements();
    bindEvents();
    loadSettings().finally(function () {
      loadMessages();
      refreshStats();
    });
    setInterval(poll, 2000);
    poll();
  });

  function cacheElements() {
    el.tabs = document.getElementById('platformTabs');
    el.list = document.getElementById('messageList');
    el.listEmpty = document.getElementById('listEmpty');
    el.search = document.getElementById('searchInput');
    el.statsBar = document.getElementById('statsBar');
    el.serverState = document.getElementById('serverState');

    el.detailPlaceholder = document.getElementById('detailPlaceholder');
    el.detailContent = document.getElementById('detailContent');
    el.dPlatform = document.getElementById('dPlatform');
    el.dApi = document.getElementById('dApi');
    el.dTitle = document.getElementById('dTitle');
    el.dMeta = document.getElementById('dMeta');
    el.dBadges = document.getElementById('dBadges');
    el.viewPreview = document.getElementById('viewPreview');
    el.viewRaw = document.getElementById('viewRaw');
    el.viewPayload = document.getElementById('viewPayload');
    el.viewResponse = document.getElementById('viewResponse');
    el.viewTabs = document.querySelectorAll('[data-view]');

    el.countAll = document.getElementById('countAll');
    el.countFeishu = document.getElementById('countFeishu');
    el.countDingtalk = document.getElementById('countDingtalk');
    el.countWecom = document.getElementById('countWecom');

    el.settingsModal = document.getElementById('settingsModal');
    el.tokensModal = document.getElementById('tokensModal');
    el.toast = document.getElementById('toast');
  }

  function bindEvents() {
    el.tabs.addEventListener('click', function (event) {
      var button = event.target.closest('button[data-platform]');
      if (!button) return;
      setPlatform(button.dataset.platform || '');
    });

    el.list.addEventListener('click', function (event) {
      var item = event.target.closest('.msg-item');
      if (!item) return;
      selectMessage(Number(item.dataset.id));
    });

    var searchTimer = null;
    el.search.addEventListener('input', function () {
      clearTimeout(searchTimer);
      searchTimer = setTimeout(function () {
        state.search = el.search.value.trim();
        state.selectedId = null;
        loadMessages();
      }, 300);
    });

    document.getElementById('btnRefresh').addEventListener('click', function () {
      loadMessages();
      refreshStats();
    });

    document.getElementById('btnExport').addEventListener('click', function () {
      window.location.href = '/api/export';
    });

    document.getElementById('btnClear').addEventListener('click', async function () {
      if (!confirm('确定清空当前所有消息记录？')) return;
      await api('/api/messages/clear', { method: 'POST' });
      state.selectedId = null;
      await loadMessages();
      showToast('已清空消息');
    });

    document.getElementById('btnDelete').addEventListener('click', deleteSelected);
    document.getElementById('btnCopyRaw').addEventListener('click', copySelectedJson);

    el.viewTabs.forEach(function (tab) {
      tab.addEventListener('click', function () { setView(tab.dataset.view); });
    });

    document.getElementById('btnSettings').addEventListener('click', openSettings);
    document.getElementById('btnTokens').addEventListener('click', openTokens);

    bindModalClose(el.settingsModal);
    bindModalClose(el.tokensModal);

    document.addEventListener('keydown', function (event) {
      if (event.key === 'Escape') {
        closeModal(el.settingsModal);
        closeModal(el.tokensModal);
      }
    });
  }

  function bindModalClose(modal) {
    modal.addEventListener('click', function (event) {
      if (event.target === modal) closeModal(modal);
    });
    modal.querySelectorAll('[data-close]').forEach(function (close) {
      close.addEventListener('click', function () { closeModal(modal); });
    });
  }

  // =====================================================================
  // 数据加载
  // =====================================================================

  async function poll() {
    if (document.hidden) return;
    await loadMessages(true);
    await refreshStats();
  }

  async function loadMessages(silent) {
    if (state.loading) return;
    state.loading = true;

    try {
      var params = new URLSearchParams({ limit: '500' });
      if (state.platform) params.set('platform', state.platform);
      if (state.search) params.set('q', state.search);

      var data = await api('/api/messages?' + params.toString());
      setServerState(true);

      var incoming = data.items || [];
      var maxId = incoming.length ? Math.max.apply(null, incoming.map(function (m) { return m.id; })) : 0;
      var newOnes = incoming.filter(function (m) { return m.id > state.lastTopId; });

      if (state.lastTopId > 0 && newOnes.length > 0) {
        showToast('收到 ' + newOnes.length + ' 条新消息');
      }

      if (state.lastTopId > 0 && newOnes.length > 0) {
        state.newIds = new Set(newOnes.map(function (m) { return m.id; }));
      }

      state.lastTopId = Math.max(state.lastTopId, maxId);
      state.messages = incoming;
      state.counts = data.counts || state.counts;

      if (state.selectedId != null && !incoming.some(function (m) { return m.id === state.selectedId; })) {
        state.selectedId = null;
      }

      if (state.selectedId == null && incoming.length > 0) {
        state.selectedId = incoming[0].id;
      }

      renderCounts();
      renderList();
      renderDetail();
      state.newIds = new Set();
    } catch (error) {
      setServerState(false);
      if (!silent) showToast(error.message || '加载消息失败', 'error');
    } finally {
      state.loading = false;
    }
  }

  async function refreshStats() {
    try {
      var stats = await api('/api/stats');
      setServerState(true);
      el.statsBar.innerHTML =
        '<span>消息 <b>' + state.counts.all + '</b> 条</span>' +
        '<span>平台请求 <b>' + stats.totalRequests + '</b> 次</span>' +
        '<span>错误 <b>' + stats.errors + '</b></span>' +
        '<span>平均 <b>' + stats.avgLatencyMs + '</b> ms</span>';
    } catch (_) {
      setServerState(false);
    }
  }

  async function loadSettings() {
    try {
      state.settings = await api('/api/settings');
    } catch (_) {
      state.settings = null;
    }
  }

  // =====================================================================
  // 列表
  // =====================================================================

  function setPlatform(platform) {
    state.platform = platform;
    state.selectedId = null;
    state.lastTopId = 0;
    el.tabs.querySelectorAll('button').forEach(function (button) {
      button.classList.toggle('active', (button.dataset.platform || '') === platform);
    });
    loadMessages();
  }

  function renderCounts() {
    el.countAll.textContent = state.counts.all || 0;
    el.countFeishu.textContent = state.counts.feishu || 0;
    el.countDingtalk.textContent = state.counts.dingtalk || 0;
    el.countWecom.textContent = state.counts.wecom || 0;
  }

  function renderList(force) {
    if (!state.messages.length) {
      state.listSignature = '';
      el.list.innerHTML = '';
      el.listEmpty.classList.remove('hidden');
      return;
    }

    var signature = state.messages.map(function (m) {
      return [m.id, m.status, m.recalled, m.title, m.summary].join('|');
    }).join(',');

    if (!force && signature === state.listSignature) return;
    state.listSignature = signature;

    el.listEmpty.classList.add('hidden');
    var html = state.messages.map(function (message) {
      var active = message.id === state.selectedId ? ' active' : '';
      var fresh = state.newIds.has(message.id) ? ' is-new' : '';
      var status = message.recalled ? '已撤回' : message.status === 'deleted' ? '已删除' : message.status === 'completed' ? '已完成' : '';
      var recipients = message.recipients || '—';

      return '<button class="msg-item' + active + fresh + '" data-id="' + message.id + '">' +
        '<span class="platform-icon icon-' + esc(message.platform) + '">' + platformLetter(message.platform) + '</span>' +
        '<span class="msg-main">' +
        '<span class="msg-row"><span class="msg-title">' + esc(message.title || kindLabel(message.kind)) + '</span>' +
        '<span class="msg-time">' + relativeTime(message.receivedAt) + '</span></span>' +
        '<span class="msg-summary">' + esc(message.summary || '（无正文）') + '</span>' +
        '<span class="msg-foot"><span class="chip">' + esc(kindLabel(message.kind)) + '</span>' +
        '<span class="msg-to">' + esc(recipients) + '</span>' +
        (status ? '<span class="chip chip-status">' + esc(status) + '</span>' : '') +
        '</span></span></button>';
    }).join('');

    el.list.innerHTML = html;
  }

  function platformLetter(platform) {
    return platform === 'feishu' ? '飞' : platform === 'dingtalk' ? '钉' : platform === 'wecom' ? '企' : '?';
  }

  function kindLabel(kind) {
    return KIND_LABELS[kind] || kind || '消息';
  }

  function relativeTime(value) {
    if (!value) return '';
    var date = new Date(value);
    if (isNaN(date.getTime())) return '';

    var diff = Date.now() - date.getTime();
    if (diff < 60 * 1000) return '刚刚';
    if (diff < 60 * 60 * 1000) return Math.floor(diff / 60000) + ' 分钟前';

    var now = new Date();
    var sameDay = date.toDateString() === now.toDateString();
    if (sameDay) return pad(date.getHours()) + ':' + pad(date.getMinutes());

    var yesterday = new Date(now);
    yesterday.setDate(now.getDate() - 1);
    if (date.toDateString() === yesterday.toDateString()) return '昨天 ' + pad(date.getHours()) + ':' + pad(date.getMinutes());

    return (date.getMonth() + 1) + '-' + date.getDate() + ' ' + pad(date.getHours()) + ':' + pad(date.getMinutes());
  }

  function pad(value) { return value < 10 ? '0' + value : String(value); }

  // =====================================================================
  // 详情
  // =====================================================================

  function selectMessage(id) {
    state.selectedId = id;
    renderList(true);
    renderDetail(true);
  }

  function selectedMessage() {
    return state.messages.find(function (m) { return m.id === state.selectedId; }) || null;
  }

  function settingsFor(platform) {
    var platforms = (state.settings && state.settings.platforms) || {};
    return platforms[platform] || {};
  }

  function renderDetail(force) {
    var message = selectedMessage();
    if (!message) {
      state.detailSignature = '';
      el.detailContent.classList.add('hidden');
      el.detailPlaceholder.classList.remove('hidden');
      return;
    }

    var appName = settingsFor(message.platform).appName || 'AskForm';
    var signature = [message.id, message.status, message.recalled, message.title, message.summary, appName].join('|');
    if (!force && signature === state.detailSignature) return;
    state.detailSignature = signature;

    el.detailPlaceholder.classList.add('hidden');
    el.detailContent.classList.remove('hidden');

    var platformLabel = PLATFORM_LABELS[message.platform] || message.platform;
    el.dPlatform.textContent = platformLabel;
    el.dPlatform.className = 'badge badge-' + message.platform;
    el.dApi.textContent = message.api || '';

    el.dTitle.textContent = message.title || kindLabel(message.kind);

    var meta = [];
    meta.push('接收时间 ' + absoluteTime(message.receivedAt));
    if (message.recipients) meta.push('接收人 ' + message.recipients);
    if (message.messageId) meta.push('消息 ID ' + message.messageId);
    if (message.taskId && message.taskId !== message.messageId) meta.push('任务 ID ' + message.taskId);
    if (message.appId) meta.push('App ID ' + message.appId);
    if (message.agentId) meta.push('Agent ID ' + message.agentId);
    el.dMeta.innerHTML = meta.map(function (text) {
      return '<span>' + esc(text) + '</span>';
    }).join('');

    var badges = [];
    if (message.recalled) badges.push('<span class="msg-badge recalled">已撤回</span>');
    if (message.status === 'deleted') badges.push('<span class="msg-badge deleted">已删除</span>');
    if (message.status === 'completed') badges.push('<span class="msg-badge completed">已完成</span>');
    el.dBadges.innerHTML = badges.join('');

    var enriched = Object.assign({}, message, { appName: appName });
    el.viewPreview.innerHTML = renderPreview(enriched);

    el.viewRaw.textContent = prettyOrRaw(message.request);
    el.viewPayload.textContent = prettyOrRaw(message.payload);
    el.viewResponse.textContent = prettyOrRaw(message.response);

    setView(state.view);
  }

  function setView(view) {
    state.view = view;
    el.viewTabs.forEach(function (tab) {
      tab.classList.toggle('active', tab.dataset.view === view);
    });

    el.viewPreview.classList.toggle('hidden', view !== 'preview');
    el.viewRaw.classList.toggle('hidden', view !== 'raw');
    el.viewPayload.classList.toggle('hidden', view !== 'payload');
    el.viewResponse.classList.toggle('hidden', view !== 'response');
  }

  function prettyOrRaw(value) {
    if (!value) return '（无）';
    try {
      return JSON.stringify(JSON.parse(value), null, 2);
    } catch (_) {
      return String(value);
    }
  }

  async function deleteSelected() {
    var message = selectedMessage();
    if (!message) return;
    if (!confirm('删除这条消息记录？')) return;

    await api('/api/messages/' + message.id, { method: 'DELETE' });
    state.selectedId = null;
    await loadMessages();
    showToast('已删除');
  }

  function copySelectedJson() {
    var message = selectedMessage();
    if (!message) return;

    var text = JSON.stringify(message, null, 2);
    copyText(text).then(function () { showToast('已复制消息 JSON'); });
  }

  // =====================================================================
  // 设置
  // =====================================================================

  function openSettings() {
    var settings = state.settings || defaultSettings();
    state.settings = settings;

    setValue('settingMaxMessages', settings.maxMessages);
    document.getElementById('settingPersist').checked = settings.persistMessages !== false;
    setValue('settingFailureRate', settings.failureRate || 0);
    setValue('settingMinLatency', settings.minLatencyMs || 0);
    setValue('settingMaxLatency', settings.maxLatencyMs || 0);

    ['feishu', 'dingtalk', 'wecom'].forEach(function (platform) {
      var data = (settings.platforms || {})[platform] || {};
      setValue('ttl-' + platform, data.tokenTtlSeconds || 7200);
      document.getElementById('strict-' + platform).checked = data.strictTokenValidation !== false;
      setValue('name-' + platform, data.appName || 'AskForm');
    });

    var save = document.getElementById('btnSaveSettings');
    save.onclick = saveSettings;
    document.getElementById('btnResetSettings').onclick = function () {
      document.getElementById('settingMaxMessages').value = 5000;
      document.getElementById('settingPersist').checked = true;
      document.getElementById('settingFailureRate').value = 0;
      document.getElementById('settingMinLatency').value = 0;
      document.getElementById('settingMaxLatency').value = 0;
      ['feishu', 'dingtalk', 'wecom'].forEach(function (platform) {
        document.getElementById('ttl-' + platform).value = 7200;
        document.getElementById('strict-' + platform).checked = true;
        document.getElementById('name-' + platform).value = 'AskForm';
      });
    };

    document.querySelectorAll('[data-ttl]').forEach(function (chip) {
      chip.onclick = function () {
        document.getElementById('ttl-' + chip.dataset.platform).value = chip.dataset.ttl;
      };
    });

    showModal(el.settingsModal);
  }

  async function saveSettings() {
    var platforms = {};
    ['feishu', 'dingtalk', 'wecom'].forEach(function (platform) {
      platforms[platform] = {
        tokenTtlSeconds: numberValue('ttl-' + platform, 7200),
        strictTokenValidation: document.getElementById('strict-' + platform).checked,
        appName: document.getElementById('name-' + platform).value.trim() || 'AskForm'
      };
    });

    var payload = {
      platforms: platforms,
      maxMessages: numberValue('settingMaxMessages', 5000),
      persistMessages: document.getElementById('settingPersist').checked,
      failureRate: floatValue('settingFailureRate', 0),
      minLatencyMs: numberValue('settingMinLatency', 0),
      maxLatencyMs: numberValue('settingMaxLatency', 0)
    };

    try {
      state.settings = await api('/api/settings', {
        method: 'PUT',
        body: JSON.stringify(payload)
      });
      closeModal(el.settingsModal);
      renderDetail(true);
      showToast('设置已保存');
    } catch (error) {
      showToast(error.message || '保存失败', 'error');
    }
  }

  function defaultSettings() {
    return {
      platforms: {
        feishu: { tokenTtlSeconds: 7200, strictTokenValidation: true, appName: 'AskForm' },
        dingtalk: { tokenTtlSeconds: 7200, strictTokenValidation: true, appName: 'AskForm' },
        wecom: { tokenTtlSeconds: 7200, strictTokenValidation: true, appName: 'AskForm' }
      },
      maxMessages: 5000,
      persistMessages: true,
      failureRate: 0,
      minLatencyMs: 0,
      maxLatencyMs: 0
    };
  }

  // =====================================================================
  // Token 管理
  // =====================================================================

  function openTokens() {
    showModal(el.tokensModal);
    loadTokens();
    clearInterval(state.tokensTimer);
    state.tokensTimer = setInterval(function () {
      if (el.tokensModal.classList.contains('hidden')) return;
      loadTokens();
    }, 3000);
  }

  async function loadTokens() {
    try {
      var data = await api('/api/tokens');
      renderTokens(data);
    } catch (error) {
      showToast(error.message || '加载 Token 失败', 'error');
    }
  }

  function renderTokens(data) {
    var body = document.getElementById('tokenRows');
    var items = data.items || [];

    if (!items.length) {
      body.innerHTML = '<tr><td colspan="6" class="table-empty">还没有签发过 Token。调用任一平台的取 token 接口后，这里会显示令牌有效期。</td></tr>';
    } else {
      body.innerHTML = items.map(function (item) {
        var remaining = Math.max(0, Math.round((new Date(item.expiresAt).getTime() - Date.now()) / 1000));
        var expired = remaining <= 0;
        var stateText = item.revoked ? '已吊销' : expired ? '已过期' : '有效';
        var stateClass = item.revoked ? 'revoked' : expired ? 'expired' : 'valid';
        var masked = item.token.length > 26
          ? item.token.slice(0, 14) + '…' + item.token.slice(-8)
          : item.token;

        return '<tr>' +
          '<td><span class="badge badge-' + esc(item.platform) + '">' + esc(PLATFORM_LABELS[item.platform] || item.platform) + '</span></td>' +
          '<td><code class="token-id">' + esc(item.appId || '—') + '</code></td>' +
          '<td><code class="token-value" title="点击复制" data-copy="' + esc(item.token) + '">' + esc(masked) + '</code></td>' +
          '<td>' + (item.revoked ? '—' : remaining + 's') + '</td>' +
          '<td>' + absoluteTime(item.expiresAt) + '</td>' +
          '<td><span class="token-state ' + stateClass + '">' + stateText + '</span>' +
          (item.revoked ? '' : ' <button class="link-btn" data-revoke="' + esc(item.token) + '">吊销</button>') +
          '</td></tr>';
      }).join('');
    }

    body.querySelectorAll('[data-copy]').forEach(function (node) {
      node.onclick = function () {
        copyText(node.dataset.copy).then(function () { showToast('Token 已复制'); });
      };
    });

    body.querySelectorAll('[data-revoke]').forEach(function (node) {
      node.onclick = async function () {
        await api('/api/tokens/revoke', {
          method: 'POST',
          body: JSON.stringify({ token: node.dataset.revoke })
        });
        loadTokens();
        showToast('Token 已吊销');
      };
    });

    var defaults = data.defaults || {};
    document.getElementById('tokenDefaults').textContent =
      '默认有效期：飞书 ' + defaults.feishu + 's · 钉钉 ' + defaults.dingtalk + 's · 企业微信 ' + defaults.wecom + 's（与官方一致的 7200 秒，可在设置中修改）';

    document.getElementById('btnExpireAll').onclick = async function () {
      if (!confirm('让所有平台当前签发的 Token 立即过期？调用方需要重新获取 Token。')) return;
      await api('/api/tokens/expire', { method: 'POST', body: '{}' });
      loadTokens();
      showToast('已让全部 Token 过期');
    };
  }

  // =====================================================================
  // 通用
  // =====================================================================

  async function api(path, options) {
    options = options || {};
    options.headers = Object.assign({ 'Content-Type': 'application/json' }, options.headers || {});
    var response = await fetch(path, options);

    if (!response.ok) {
      var message = response.statusText;
      try {
        var body = await response.json();
        message = body.error || body.message || message;
      } catch (_) { }
      throw new Error(message || ('HTTP ' + response.status));
    }

    var contentType = response.headers.get('content-type') || '';
    return contentType.indexOf('json') >= 0 ? response.json() : response.text();
  }

  function setServerState(ok) {
    state.serverOk = ok;
    el.serverState.classList.toggle('offline', !ok);
    el.serverState.innerHTML = '<i></i>' + (ok ? '已连接' : '未连接');
  }

  function absoluteTime(value) {
    var date = new Date(value);
    if (isNaN(date.getTime())) return '—';
    return date.getFullYear() + '-' + pad(date.getMonth() + 1) + '-' + pad(date.getDate()) +
      ' ' + pad(date.getHours()) + ':' + pad(date.getMinutes()) + ':' + pad(date.getSeconds());
  }

  function setValue(id, value) {
    var node = document.getElementById(id);
    if (node) node.value = value;
  }

  function numberValue(id, fallback) {
    var value = parseInt(document.getElementById(id).value, 10);
    return isNaN(value) ? fallback : value;
  }

  function floatValue(id, fallback) {
    var value = parseFloat(document.getElementById(id).value);
    return isNaN(value) ? fallback : value;
  }

  function showModal(modal) {
    modal.classList.remove('hidden');
    document.body.classList.add('modal-open');
  }

  function closeModal(modal) {
    if (!modal) return;
    modal.classList.add('hidden');
    if (el.settingsModal.classList.contains('hidden') && el.tokensModal.classList.contains('hidden')) {
      document.body.classList.remove('modal-open');
    }
    if (modal === el.tokensModal) {
      clearInterval(state.tokensTimer);
      state.tokensTimer = null;
    }
  }

  var toastTimer = null;
  function showToast(message, type) {
    el.toast.textContent = message;
    el.toast.className = 'toast show' + (type === 'error' ? ' error' : '');
    clearTimeout(toastTimer);
    toastTimer = setTimeout(function () {
      el.toast.className = 'toast';
    }, 2600);
  }

  function copyText(text) {
    if (navigator.clipboard && window.isSecureContext) {
      return navigator.clipboard.writeText(text);
    }

    return new Promise(function (resolve) {
      var area = document.createElement('textarea');
      area.value = text;
      area.style.position = 'fixed';
      area.style.opacity = '0';
      document.body.appendChild(area);
      area.select();
      try { document.execCommand('copy'); } catch (_) { }
      document.body.removeChild(area);
      resolve();
    });
  }
})();