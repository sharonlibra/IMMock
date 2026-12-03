/* 将平台原始消息体还原为各客户端里的真实消息卡片。 */
(function () {
  'use strict';

  var md = window.MiniMarkdown.render;
  var rich = window.MiniMarkdown.rich;
  var esc = window.MiniMarkdown.escapeHtml;
  var safeUrl = window.MiniMarkdown.safeUrl;

  var PLATFORMS = {
    feishu: { name: '飞书', letter: '飞', appLabel: '机器人' },
    dingtalk: { name: '钉钉', letter: '钉', appLabel: '工作通知' },
    wecom: { name: '企业微信', letter: '企', appLabel: '应用消息' }
  };

  var CARD_TEMPLATES = {
    blue: { bg: '#3370ff', fg: '#ffffff' },
    wathet: { bg: '#d6e4ff', fg: '#1f2329' },
    turquoise: { bg: '#3bbfa0', fg: '#ffffff' },
    green: { bg: '#2ea121', fg: '#ffffff' },
    yellow: { bg: '#f5c400', fg: '#1f2329' },
    orange: { bg: '#f77234', fg: '#ffffff' },
    red: { bg: '#f54a45', fg: '#ffffff' },
    carmine: { bg: '#c0294a', fg: '#ffffff' },
    violet: { bg: '#7a5af8', fg: '#ffffff' },
    purple: { bg: '#8f5cf7', fg: '#ffffff' },
    indigo: { bg: '#4e5ff0', fg: '#ffffff' },
    grey: { bg: '#eff0f1', fg: '#1f2329' }
  };

  function parseJson(value) {
    if (value == null) return null;
    if (typeof value === 'object') return value;
    try { return JSON.parse(value); } catch (_) { return null; }
  }

  function pad(value) { return value < 10 ? '0' + value : String(value); }

  function timeOf(value) {
    var date = value ? new Date(value) : new Date();
    if (isNaN(date.getTime())) date = new Date();
    return pad(date.getHours()) + ':' + pad(date.getMinutes());
  }

  function dateTimeOf(value) {
    var date = value ? new Date(value) : null;
    if (!date || isNaN(date.getTime())) return '';
    return date.getFullYear() + '-' + pad(date.getMonth() + 1) + '-' + pad(date.getDate()) +
      ' ' + pad(date.getHours()) + ':' + pad(date.getMinutes());
  }

  function mediaUrl(id) {
    return id ? '/api/media/' + encodeURIComponent(String(id).replace(/^"|"$/g, '')) : '';
  }

  function appName(msg) {
    return (msg.appName || (PLATFORMS[msg.platform] || {}).name || 'AskForm');
  }

  function statusBar(msg) {
    return '<div class="statusbar"><span class="status-time">' + timeOf(msg.receivedAt) + '</span>' +
      '<span class="status-icons"><i class="sig"></i><i class="wifi"></i><i class="batt"></i></span></div>';
  }

  function appBar(msg, title, sub) {
    var platform = msg.platform;
    return '<div class="appbar appbar-' + platform + '">' +
      '<span class="appbar-back">‹</span>' +
      '<span class="appbar-title">' + esc(title) + (sub ? '<small>' + esc(sub) + '</small>' : '') + '</span>' +
      '<span class="appbar-more">⋯</span>' +
      '</div>';
  }

  function composer(platform) {
    var placeholder = platform === 'dingtalk' ? '发送消息…' : platform === 'feishu' ? '发送消息…' : '输入消息…';
    return '<div class="composer composer-' + platform + '">' +
      '<span class="composer-plus">＋</span>' +
      '<span class="composer-input">' + placeholder + '</span>' +
      '<span class="composer-extra">◉</span>' +
      '</div>';
  }

  function phone(msg, headerTitle, sub, body) {
    return '<div class="phone-frame phone-' + msg.platform + '">' +
      '<div class="phone-screen">' +
      statusBar(msg) +
      appBar(msg, headerTitle, sub) +
      '<div class="chat chat-' + msg.platform + '">' +
      '<div class="chat-date">今天 ' + timeOf(msg.receivedAt) + '</div>' +
      body +
      '</div>' +
      composer(msg.platform) +
      '</div>' +
      '</div>';
  }

  // =====================================================================
  // 飞书
  // =====================================================================

  function feishuTextOf(node) {
    if (!node) return '';
    if (typeof node === 'string') return node;
    if (node.tag === 'plain_text' || node.tag === 'lark_md' || node.tag === 'text') {
      return node.content || node.text || '';
    }
    return node.content || node.text || '';
  }

  function feishuPostText(post) {
    if (!post) return '';
    var lang = post.zh_cn || post.en_us || post;
    var rows = lang.content || [];
    var lines = [];

    rows.forEach(function (row) {
      (row || []).forEach(function (cell) {
        if (!cell) return;
        if (cell.tag === 'md' || cell.tag === 'text') lines.push(cell.text || '');
        else if (cell.tag === 'a') lines.push('[' + (cell.text || '') + '](' + (cell.href || '') + ')');
        else if (cell.tag === 'at') lines.push('@' + (cell.user_name || cell.user_id || ''));
      });
    });

    return lines.join('\n');
  }

  function feishuCard(card) {
    var header = card.header || {};
    var titleNode = header.title || {};
    var title = feishuTextOf(titleNode) || '消息卡片';
    var template = CARD_TEMPLATES[header.template] || CARD_TEMPLATES.blue;
    var elements = ((card.body || {}).elements) || [];
    var body = '';
    var buttons = [];

    elements.forEach(function (element) {
      if (!element) return;
      var tag = element.tag;

      if (tag === 'markdown' || tag === 'markdown_v2') {
        body += '<div class="md">' + md(element.content || '') + '</div>';
      } else if (tag === 'div') {
        var text = element.text;
        if (text && (text.tag === 'lark_md' || text.tag === 'markdown')) body += '<div class="md">' + md(text.content || '') + '</div>';
        else if (text) body += '<div class="fs-plain">' + esc(feishuTextOf(text)) + '</div>';
      } else if (tag === 'hr') {
        body += '<div class="fs-hr"></div>';
      } else if (tag === 'note') {
        var notes = (element.elements || []).map(feishuTextOf).join(' ');
        if (notes) body += '<div class="fs-note">' + esc(notes) + '</div>';
      } else if (tag === 'button') {
        var behavior = (element.behaviors || [])[0] || {};
        var url = behavior.default_url || behavior.url || '';
        var label = feishuTextOf(element.text) || '查看详情';
        buttons.push('<a class="fs-btn ' + (element.type === 'primary' ? 'primary' : '') + '" href="' +
          safeUrl(url) + '" target="_blank" rel="noreferrer">' + esc(label) + '</a>');
      }
    });

    return '<div class="fs-card">' +
      '<div class="fs-card-head" style="background:' + template.bg + ';color:' + template.fg + '">' +
      '<span class="fs-card-title">' + esc(title) + '</span></div>' +
      '<div class="fs-card-body">' + body + buttons.join('') + '</div>' +
      '</div>';
  }

  function feishuTask(msg, payload) {
    var done = msg.status === 'completed';
    var due = payload.due && payload.due.time ? new Date(payload.due.time * 1000) : null;
    var desc = payload.rich_description || payload.description || '';
    var title = payload.rich_summary || payload.summary || msg.title || '飞书任务';

    return '<div class="fs-task">' +
      '<div class="fs-task-row">' +
      '<span class="task-check ' + (done ? 'done' : '') + '">' + (done ? '✓' : '') + '</span>' +
      '<span class="fs-task-title ' + (done ? 'done' : '') + '">' + esc(title) + '</span>' +
      '</div>' +
      (desc ? '<div class="md fs-task-desc">' + md(desc) + '</div>' : '') +
      (due ? '<div class="fs-task-meta">截止时间 ' + dateTimeOf(due) + '</div>' : '') +
      '<div class="fs-task-actions"><a class="fs-btn ghost" href="' +
      safeUrl(msg.url || '#') + '" target="_blank" rel="noreferrer">查看详情</a></div>' +
      '</div>';
  }

  function renderFeishu(msg) {
    var payload = parseJson(msg.payload) || {};
    var content = parseJson(payload.content);
    var kind = msg.kind || payload.msg_type || 'text';
    var body = '';

    if (msg.kind === 'task') {
      body = feishuTask(msg, payload);
    } else if (kind === 'text') {
      body = '<div class="bubble fs-bubble fs-text">' +
        '<div class="md">' + md((content && content.text) || msg.summary || '') + '</div></div>';
    } else if (kind === 'post') {
      var post = content || {};
      var lang = post.zh_cn || post.en_us || post;
      var title = (lang && lang.title) || '';
      body = '<div class="bubble fs-bubble fs-post">' +
        (title ? '<div class="fs-post-title">' + esc(title) + '</div>' : '') +
        '<div class="md">' + md(feishuPostText(post)) + '</div></div>';
    } else if (kind === 'interactive') {
      body = '<div class="fs-card-wrap">' + feishuCard(content || {}) + '</div>';
    } else if (kind === 'image') {
      var imageKey = content && content.image_key;
      body = '<div class="bubble fs-bubble"><div class="media-missing">图片消息 · ' + esc(imageKey || 'image_key') + '</div></div>';
    } else {
      body = '<div class="bubble fs-bubble"><div class="md">' + md(msg.summary || '') + '</div></div>';
    }

    var inner = '<div class="chat-row chat-row-' + (kind === 'interactive' || kind === 'task' ? 'card' : 'text') + '">' +
      '<div class="avatar fs-avatar">' + esc((appName(msg)[0] || '应')) + '</div>' +
      '<div class="chat-main">' +
      '<div class="sender">' + esc(appName(msg)) + '<span class="sender-tag">' + esc(PLATFORMS.feishu.appLabel) + '</span></div>' +
      (msg.recalled ? '<div class="recalled-card">' + body + '<div class="recall-mask">该消息已被撤回</div></div>' : body) +
      '</div></div>';

    return phone(msg, appName(msg), '', inner);
  }

  // =====================================================================
  // 钉钉
  // =====================================================================

  function dingTalkPayload(msg) {
    if (msg.kind === 'todo') return parseJson(msg.payload) || {};
    return parseJson(msg.payload) || {};
  }

  function dingTalkCardTop(msg) {
    return '<div class="dt-card-top">' +
      '<div class="dt-app-icon">' + esc((appName(msg)[0] || '钉')) + '</div>' +
      '<div class="dt-app-info"><div class="dt-app-name">' + esc(appName(msg)) + '</div>' +
      '<div class="dt-app-sub">工作通知</div></div>' +
      '<div class="dt-card-time">' + timeOf(msg.receivedAt) + '</div>' +
      '</div>';
  }

  function dingTalkBody(msg, payload) {
    var type = (payload.msgtype || msg.kind || 'text').toLowerCase();

    if (type === 'text') {
      return '<div class="md">' + md(((payload.text || {}).content) || msg.summary || '') + '</div>';
    }

    if (type === 'markdown') {
      var markdown = payload.markdown || {};
      return (markdown.title ? '<div class="dt-md-title">' + esc(markdown.title) + '</div>' : '') +
        '<div class="md">' + md(markdown.text || '') + '</div>';
    }

    if (type === 'action_card') {
      var card = payload.action_card || {};
      var btnText = card.single_title || msg.buttonText || '查看详情';
      var url = card.single_url || msg.url || '#';
      return (card.title ? '<div class="dt-md-title">' + esc(card.title) + '</div>' : '') +
        '<div class="md">' + md(card.markdown || '') + '</div>' +
        '<div class="dt-divider"></div>' +
        '<a class="dt-action" href="' + safeUrl(url) + '" target="_blank" rel="noreferrer">' + esc(btnText) + '</a>';
    }

    if (type === 'oa') {
      var oa = payload.oa || {};
      var head = oa.head || {};
      var oaBody = oa.body || {};
      var color = String(head.bgcolor || '4DA9EB').replace(/^#/, '').replace(/[^0-9a-fA-F]/g, '');
      var url2 = oa.message_url || oa.pc_message_url || '#';
      return '<div class="dt-oa">' +
        '<div class="dt-oa-head" style="background:#' + esc(color) + '">' + esc(head.text || 'AskForm') + '</div>' +
        '<div class="dt-oa-body">' +
        (oaBody.title ? '<div class="dt-oa-title">' + esc(oaBody.title) + '</div>' : '') +
        '<div class="md">' + md(oaBody.content || '') + '</div>' +
        '</div>' +
        '<a class="dt-action" href="' + safeUrl(url2) + '" target="_blank" rel="noreferrer">查看详情</a>' +
        '</div>';
    }

    if (type === 'image') {
      var media = (payload.image || {}).media_id || msg.mediaId;
      if (media) return '<img class="dt-image" src="' + mediaUrl(media) + '" alt="图片消息">';
      return '<div class="media-missing">图片消息（media_id 不可用）</div>';
    }

    if (type === 'link') {
      var link = payload.link || {};
      return '<div class="dt-md-title">' + esc(link.title || '链接消息') + '</div>' +
        '<div class="dt-link-text">' + esc(link.text || '') + '</div>' +
        '<div class="dt-link-url">' + esc(link.message_url || '') + '</div>';
    }

    if (type === 'todo') {
      var done = msg.status === 'completed' || payload.done === true;
      var due = payload.dueTime ? new Date(Number(payload.dueTime)) : null;
      var detail = payload.detailUrl || {};
      return '<div class="dt-todo">' +
        '<div class="dt-todo-row"><span class="task-check ' + (done ? 'done' : '') + '">' + (done ? '✓' : '') + '</span>' +
        '<span class="dt-todo-title ' + (done ? 'done' : '') + '">' + esc(payload.subject || msg.title) + '</span></div>' +
        (payload.description ? '<div class="md dt-todo-desc">' + md(payload.description) + '</div>' : '') +
        (due ? '<div class="dt-todo-meta">截止时间 ' + dateTimeOf(due) + '</div>' : '') +
        '<a class="dt-action" href="' + safeUrl(detail.pcUrl || detail.appUrl || '#') + '" target="_blank" rel="noreferrer">去完成</a>' +
        '</div>';
    }

    return '<div class="md">' + md(msg.summary || '') + '</div>';
  }

  function renderDingTalk(msg) {
    var payload = dingTalkPayload(msg);
    var card = '<div class="dt-card">' + dingTalkCardTop(msg) +
      '<div class="dt-card-body">' + dingTalkBody(msg, payload) + '</div></div>';

    if (msg.recalled) {
      card = '<div class="recalled-card">' + card + '<div class="recall-mask">该消息已被撤回</div></div>';
    }

    var inner = '<div class="chat-row">' +
      '<div class="avatar dt-avatar">' + esc((appName(msg)[0] || '钉')) + '</div>' +
      '<div class="chat-main"><div class="sender">' + esc(appName(msg)) + '</div>' + card + '</div>' +
      '</div>';

    return phone(msg, '工作通知', '', inner);
  }

  // =====================================================================
  // 企业微信
  // =====================================================================

  function renderWeCom(msg) {
    var payload = parseJson(msg.payload) || {};
    var type = (payload.msgtype || msg.kind || 'text').toLowerCase();
    var body = '';

    if (type === 'text') {
      body = '<div class="wc-bubble"><div class="md">' + md(((payload.text || {}).content) || msg.summary || '') + '</div></div>';
    } else if (type === 'markdown') {
      body = '<div class="wc-bubble"><div class="md">' + md(((payload.markdown || {}).content) || '') + '</div></div>';
    } else if (type === 'textcard') {
      var card = payload.textcard || {};
      var linkText = card.btntxt || msg.buttonText || '详情';
      body = '<div class="wc-card">' +
        '<div class="wc-card-title">' + esc(card.title || msg.title) + '</div>' +
        '<div class="wc-card-desc md">' + rich(card.description || '') + '</div>' +
        '<div class="wc-card-foot"><span class="wc-card-time">' + timeOf(msg.receivedAt) + '</span>' +
        '<a class="wc-link" href="' + safeUrl(card.url || msg.url || '#') + '" target="_blank" rel="noreferrer">' +
        esc(linkText) + ' ›</a></div>' +
        '</div>';
    } else if (type === 'news') {
      var articles = ((payload.news || {}).articles) || [];
      body = '<div class="wc-news">' + articles.map(function (article) {
        return '<a class="wc-news-item" href="' + safeUrl(article.url || '#') + '" target="_blank" rel="noreferrer">' +
          '<div class="wc-news-text"><div class="wc-news-title">' + esc(article.title || '') + '</div>' +
          '<div class="wc-news-desc">' + esc(article.description || '') + '</div></div>' +
          (article.picurl ? '<img src="' + safeUrl(article.picurl) + '" alt="">' : '') +
          '</a>';
      }).join('') + '</div>';
    } else if (type === 'image') {
      var media = (payload.image || {}).media_id || msg.mediaId;
      body = media ? '<img class="wc-image" src="' + mediaUrl(media) + '" alt="图片消息">'
        : '<div class="wc-bubble"><div class="media-missing">图片消息（media_id 不可用）</div></div>';
    } else {
      body = '<div class="wc-bubble"><div class="md">' + md(msg.summary || '') + '</div></div>';
    }

    if (msg.recalled) {
      body = '<div class="recalled-card">' + body + '<div class="recall-mask">该消息已被撤回</div></div>';
    }

    var inner = '<div class="chat-row">' +
      '<div class="avatar wc-avatar">' + esc((appName(msg)[0] || '企')) + '</div>' +
      '<div class="chat-main"><div class="sender">' + esc(appName(msg)) + '<span class="sender-tag">应用</span></div>' +
      body + '</div></div>';

    return phone(msg, appName(msg), '', inner);
  }

  // =====================================================================

  function preview(msg) {
    if (!msg) return '';
    switch (msg.platform) {
      case 'feishu': return renderFeishu(msg);
      case 'dingtalk': return renderDingTalk(msg);
      case 'wecom': return renderWeCom(msg);
      default: return '<div class="unknown-platform">未知平台：' + esc(msg.platform) + '</div>';
    }
  }

  window.IMMockRender = {
    preview: preview,
    platforms: PLATFORMS,
    timeOf: timeOf,
    parseJson: parseJson
  };
})();