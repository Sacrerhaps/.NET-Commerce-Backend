/* Commerce panel: small rich text editor (no external libraries, the code is in the repo). Usage:
     <textarea name="Form.Description" data-rich-text>…saved HTML…</textarea>
   It puts a toolbar and an editable box in place of the field; the textarea is hidden and still posted with the form. Buttons: bold,
   italic, H2, H3, paragraph, bulleted and numbered list, add link, remove link, clear format; Ctrl/Cmd+B and +I work too. The textarea is
   not written until the text is touched: the saved HTML goes back unchanged and is not counted as a change for nothing.
   Security is on the server: on save Shared/HtmlCleaner keeps only the allowed tags; saved HTML put into the box is filtered here
   with the same list (safeContent). With scripts off the textarea is edited as HTML and the server cleans it again. */
(function () {
  'use strict';

  var COMMANDS = [
    { name: 'Bold', label: 'B', command: 'bold' },
    { name: 'Italic', label: 'I', command: 'italic' },
    { name: 'Heading (H2)', label: 'H2', command: 'formatBlock', value: 'H2' },
    { name: 'Subheading (H3)', label: 'H3', command: 'formatBlock', value: 'H3' },
    { name: 'Paragraph', label: '¶', command: 'formatBlock', value: 'P' },
    { name: 'Bulleted list', label: '• List', command: 'insertUnorderedList' },
    { name: 'Numbered list', label: '1. List', command: 'insertOrderedList' },
    { name: 'Add link', label: 'Link', command: 'createLink' },
    { name: 'Remove link', label: 'Unlink', command: 'unlink' },
    { name: 'Clear format', label: 'Clear', command: 'removeFormat' },
  ];

  /* Links the server accepts: http(s), mailto, phone or a path inside the site. */
  function validAddress(a) {
    return /^(https?:\/\/|mailto:|phone:|\/(?!\/))/i.test(a);
  }

  /* Before saved HTML is put into the editing box it is parsed inside a <template> (scripts do not run, images do not load),
     tags outside the server allowed list (HtmlCleaner) are unwrapped, script-like tags are dropped with their content, and the only
     attribute left is a valid href. A description written outside the panel (for example by a tool) cannot run code in the panel either.
     The real cleanup is still on the server; this only protects the editor itself. */
  var ALLOWED = { P: 1, BR: 1, STRONG: 1, B: 1, EM: 1, I: 1, H2: 1, H3: 1, UL: 1, OL: 1, LI: 1, A: 1 };
  var DISCARDED = /^(SCRIPT|STYLE|IFRAME|OBJECT|EMBED|TEMPLATE|NOSCRIPT|SVG|MATH|TEXTAREA|SELECT|BUTTON|LINK|META|BASE|FORM|INPUT|IMG|VIDEO|AUDIO)$/;

  function clear(node) {
    Array.prototype.slice.call(node.childNodes).forEach(function (c) {
      if (c.nodeType === 3) return; // text
      if (c.nodeType !== 1) { c.parentNode.removeChild(c); return; } // comments etc.
      var name = c.nodeName.toUpperCase();
      if (DISCARDED.test(name)) { c.parentNode.removeChild(c); return; }
      clear(c);
      if (!ALLOWED[name]) {
        while (c.firstChild) c.parentNode.insertBefore(c.firstChild, c);
        c.parentNode.removeChild(c);
        return;
      }
      Array.prototype.slice.call(c.attributes).forEach(function (a) {
        if (!(name === 'A' && a.name === 'href' && validAddress(a.value.trim()))) c.removeAttribute(a.name);
      });
    });
  }

  function safeContent(html) {
    var template = document.createElement('template');
    template.innerHTML = html || '';
    clear(template.content);
    return template.content;
  }

  function setup(field) {
    if (field.dataset.richSetup === '1') return;
    field.dataset.richSetup = '1';

    var wrap = document.createElement('div');
    wrap.className = 'p-zm';
    var tool = document.createElement('div');
    tool.className = 'p-zm__tool';
    tool.setAttribute('role', 'toolbar');
    tool.setAttribute('aria-label', 'Text format');
    var box = document.createElement('div');
    box.className = 'p-zm__field';
    box.contentEditable = 'true';
    box.setAttribute('role', 'textbox');
    box.setAttribute('aria-multiline', 'true');
    var label = field.id ? document.querySelector('label[for="' + field.id + '"]') : null;
    if (label) {
      if (!label.id) label.id = field.id + '-label';
      box.setAttribute('aria-labelledby', label.id);
      label.addEventListener('click', function (e) { e.preventDefault(); box.focus(); });
    }
    if (field.getAttribute('aria-describedby')) box.setAttribute('aria-describedby', field.getAttribute('aria-describedby'));
    box.appendChild(safeContent(field.value));

    function syncField() { field.value = box.innerHTML; }

    COMMANDS.forEach(function (k) {
      var d = document.createElement('button');
      d.type = 'button';
      d.textContent = k.label;
      d.title = k.name;
      d.setAttribute('aria-label', k.name);
      d.addEventListener('mousedown', function (e) { e.preventDefault(); }); // keep the selection in the box
      d.addEventListener('click', function () {
        box.focus();
        if (k.command === 'createLink') {
          var address = window.prompt('Link address (https://… or a path inside the site such as /products/…):', 'https://');
          if (!address) return;
          address = address.trim();
          if (!validAddress(address)) { window.alert('The address must start with https://, mailto:, phone: or /.'); return; }
          document.execCommand('createLink', false, address);
        } else {
          document.execCommand(k.command, false, k.value || null);
        }
        syncField();
      });
      tool.appendChild(d);
    });

    box.addEventListener('input', function () {
      // Text typed into an empty box becomes a paragraph (the server also wraps loose root text into a paragraph).
      var first = box.firstChild;
      if (first && first.nodeType === 3 && first.data.trim()) document.execCommand('formatBlock', false, 'p');
      syncField();
    });
    box.addEventListener('focus', function () {
      try { document.execCommand('defaultParagraphSeparator', false, 'p'); } catch (e) { /* old browser */ }
    });

    wrap.appendChild(tool);
    wrap.appendChild(box);
    field.parentNode.insertBefore(wrap, field);
    field.hidden = true;
  }

  function setupAll() {
    Array.prototype.forEach.call(document.querySelectorAll('textarea[data-rich-text]'), setup);
  }

  window.CommerceRichText = { setup: setup };
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', setupAll); else setupAll();
})();
