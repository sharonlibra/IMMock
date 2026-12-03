/* MiniMarkdown: 一个零依赖的 Markdown 子集渲染器，用于还原消息正文。 */
(function () {
  'use strict';

  function escapeHtml(value) {
    return String(value == null ? '' : value)
      .replace(/&/g, '&amp;')
      .replace(/</g, '&lt;')
      .replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;')
      .replace(/'/g, '&#39;');
  }

  function safeUrl(url) {
    var value = String(url || '').trim();
    return /^(https?:\/\/|\/)/i.test(value) ? escapeHtml(value) : '#';
  }

  // 用于已经 escapeHtml 过的文本（inline 解析时 URL 已转义，避免二次转义 &）
  function safeUrlEscaped(url) {
    var value = String(url || '').trim();
    return /^(https?:\/\/|\/)/i.test(value) ? value : '#';
  }

  function inline(text) {
    var value = escapeHtml(text);

    // code spans
    var codes = [];
    value = value.replace(/`([^`]+)`/g, function (_, code) {
      codes.push(code);
      return '\u0000' + (codes.length - 1) + '\u0000';
    });

    value = value.replace(/\*\*([^*]+)\*\*/g, '<strong>$1</strong>');
    value = value.replace(/__([^_]+)__/g, '<strong>$1</strong>');
    value = value.replace(/~~([^~]+)~~/g, '<del>$1</del>');
    value = value.replace(/(^|[^*])\*([^*\n]+)\*/g, '$1<em>$2</em>');
    value = value.replace(/(^|[^_])_([^_\n]+)_/g, '$1<em>$2</em>');

    value = value.replace(/!\[([^\]]*)\]\(([^)]+)\)/g, function (_, alt, url) {
      return '<img class="md-img" src="' + safeUrlEscaped(url) + '" alt="' + alt + '">';
    });
    value = value.replace(/\[([^\]]+)\]\(([^)]+)\)/g, function (_, label, url) {
      return '<a href="' + safeUrlEscaped(url) + '" target="_blank" rel="noreferrer">' + label + '</a>';
    });
    value = value.replace(/(^|[\s(])(https?:\/\/[^\s<)]+)/g, function (_, prefix, url) {
      return prefix + '<a href="' + safeUrlEscaped(url) + '" target="_blank" rel="noreferrer">' + url + '</a>';
    });

    value = value.replace(/\u0000(\d+)\u0000/g, function (_, index) {
      return '<code>' + codes[Number(index)] + '</code>';
    });

    return value;
  }

  function isBlockStart(line) {
    return /^```/.test(line) ||
      /^\s{0,3}#{1,6}\s+/.test(line) ||
      /^\s{0,3}([-*_])(\s*\1){2,}\s*$/.test(line) ||
      /^\s{0,3}>/.test(line) ||
      /^\s*([-*+]|\d+[.)])\s+/.test(line) ||
      /^\s*\|/.test(line);
  }

  function renderTable(lines) {
    var rows = lines.map(function (line) {
      return line.trim().replace(/^\|/, '').replace(/\|$/, '').split('|').map(function (cell) {
        return cell.trim();
      });
    });

    if (rows.length < 2) return '<p>' + inline(lines.join(' ')) + '</p>';

    var header = rows[0];
    var body = rows.slice(2);
    var html = '<table><thead><tr>';
    header.forEach(function (cell) { html += '<th>' + inline(cell) + '</th>'; });
    html += '</tr></thead><tbody>';
    body.forEach(function (row) {
      html += '<tr>';
      row.forEach(function (cell) { html += '<td>' + inline(cell) + '</td>'; });
      html += '</tr>';
    });
    html += '</tbody></table>';
    return html;
  }

  function render(source) {
    var text = String(source == null ? '' : source).replace(/\r\n/g, '\n');
    var lines = text.split('\n');
    var html = [];
    var i = 0;

    while (i < lines.length) {
      var line = lines[i];

      if (/^```/.test(line)) {
        var language = line.replace(/^```\s*/, '').trim();
        var code = [];
        i++;
        while (i < lines.length && !/^```/.test(lines[i])) {
          code.push(lines[i]);
          i++;
        }
        i++;
        html.push('<pre class="md-code"' + (language ? ' data-lang="' + escapeHtml(language) + '"' : '') + '><code>' +
          escapeHtml(code.join('\n')) + '</code></pre>');
        continue;
      }

      if (/^\s*$/.test(line)) { i++; continue; }

      var heading = line.match(/^\s{0,3}(#{1,6})\s+(.*)$/);
      if (heading) {
        var level = heading[1].length;
        html.push('<h' + level + '>' + inline(heading[2]) + '</h' + level + '>');
        i++;
        continue;
      }

      if (/^\s{0,3}([-*_])(\s*\1){2,}\s*$/.test(line)) {
        html.push('<hr>');
        i++;
        continue;
      }

      if (/^\s{0,3}>/.test(line)) {
        var quote = [];
        while (i < lines.length && /^\s{0,3}>/.test(lines[i])) {
          quote.push(lines[i].replace(/^\s{0,3}>\s?/, ''));
          i++;
        }
        html.push('<blockquote>' + inline(quote.join('\n')) + '</blockquote>');
        continue;
      }

      if (/^\s*\|/.test(line)) {
        var table = [];
        while (i < lines.length && /^\s*\|/.test(lines[i])) {
          table.push(lines[i]);
          i++;
        }
        html.push(renderTable(table));
        continue;
      }

      var unordered = line.match(/^\s*[-*+]\s+(.*)$/);
      if (unordered) {
        var items = [];
        while (i < lines.length) {
          var item = lines[i].match(/^\s*[-*+]\s+(.*)$/);
          if (!item) break;
          items.push('<li>' + inline(item[1]) + '</li>');
          i++;
        }
        html.push('<ul>' + items.join('') + '</ul>');
        continue;
      }

      var ordered = line.match(/^\s*\d+[.)]\s+(.*)$/);
      if (ordered) {
        var orderedItems = [];
        while (i < lines.length) {
          var numbered = lines[i].match(/^\s*\d+[.)]\s+(.*)$/);
          if (!numbered) break;
          orderedItems.push('<li>' + inline(numbered[1]) + '</li>');
          i++;
        }
        html.push('<ol>' + orderedItems.join('') + '</ol>');
        continue;
      }

      var paragraph = [];
      while (i < lines.length && !/^\s*$/.test(lines[i]) && !isBlockStart(lines[i])) {
        paragraph.push(lines[i]);
        i++;
      }

      if (paragraph.length === 0) {
        // 无法识别的块，跳过，避免死循环
        paragraph.push(lines[i]);
        i++;
      }

      html.push('<p>' + inline(paragraph.join('\n')).replace(/\n/g, '<br>') + '</p>');
    }

    return html.join('\n');
  }

  // 企业微信文本卡片 description 支持有限 HTML，这里只放行安全的少量标签。
  function rich(text) {
    var value = escapeHtml(text);

    value = value.replace(/&lt;br\s*\/?&gt;/gi, '<br>');
    value = value.replace(/&lt;(\/?)(b|strong|i|em|u|s)&gt;/gi, '<$1$2>');
    value = value.replace(/&lt;(\/?)(div|p|span)(?:\s+class=&quot;([^&]*)&quot;)?\s*&gt;/gi, function (_, close, tag, cls) {
      if (close) return '</' + tag + '>';
      var safe = cls ? cls.replace(/[^a-zA-Z0-9 _-]/g, '') : '';
      return '<' + tag + (safe ? ' class="' + safe + '"' : '') + '>';
    });
    value = value.replace(/&lt;a\s+href=&quot;(https?:\/\/.+?)&quot;.*?&gt;/gi,
      '<a href="$1" target="_blank" rel="noreferrer">');
    value = value.replace(/&lt;\/a&gt;/gi, '</a>');
    value = value.replace(/\n/g, '<br>');

    return value;
  }

  window.MiniMarkdown = {
    render: render,
    rich: rich,
    escapeHtml: escapeHtml,
    safeUrl: safeUrl,
    inline: inline
  };
})();