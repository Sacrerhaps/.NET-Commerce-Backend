/* Commerce panel: image upload and focus point picker (Media screen, product Images tab). No external library.
   Upload (_MediaUpload): when files are selected or dropped, each file goes in a separate request to "Prepare" (at most 2 at a time;
   the server also processes at most 2 images at a time). The hashes of the prepared files are added to the form as hidden fields and the form is sent
   to "Upload": saving happens in a single database transaction. The reason for a rejected file
   is shown in the list and in the notification after saving. If JavaScript is off the form sends the files themselves.
   Focus (_FocusPicker): clicking the image fills the horizontal/vertical fields (0 to 1) and the square/4:5/3:2 previews update immediately;
   the fields can also be typed with the keyboard. */
(function () {
  'use strict';

  var ESZAMANLI = 2;
  var TYPES = ['image/jpeg', 'image/png', 'image/webp'];

  function el(label, klass, text) {
    var e = document.createElement(label);
    if (klass) e.className = klass;
    if (text != null) e.textContent = text;
    return e;
  }

  function hidden(form, name, value) {
    var g = document.createElement('input');
    g.type = 'hidden';
    g.name = name;
    g.value = value;
    g.setAttribute('data-media-added', '');
    form.appendChild(g);
  }

  function mb(byteValue) { return (byteValue / 1024 / 1024).toFixed(1).replace('.', ',') + ' MB'; }

  /* --- Upload --- */
  function uploadSetup(form) {
    var input = form.querySelector('[data-media-file]');
    var list = form.querySelector('[data-media-list]');
    var button = form.querySelector('[data-media-send]');
    var drop = form.querySelector('[data-media-drop]');
    var address = form.getAttribute('data-prepare');
    var max = parseInt(form.getAttribute('data-en-large'), 10) || 26214400;
    var tokenInput = form.querySelector('input[name="__RequestVerificationToken"]');
    var running = false;
    if (!input || !list || !address || !tokenInput) return;

    function row(file) {
      var li = el('li', 'p-media-status__row');
      li.appendChild(el('b', 'p-media-status__name', file.name));
      var status = el('span', 'p-media-status__text p-hint', 'Queued');
      li.appendChild(status);
      var cubuk = el('span', 'p-bar');
      var full = el('span');
      full.style.width = '0%';
      cubuk.appendChild(full);
      li.appendChild(cubuk);
      list.appendChild(li);
      return {
        write: function (text, klass) { status.textContent = text; li.className = 'p-media-status__row' + (klass ? ' ' + klass : ''); },
        percent: function (y) { full.style.width = y + '%'; }
      };
    }

    function send(file, s) {
      return new Promise(function (bitti) {
        if (file.size > max) { bitti({ error: 'The file is ' + mb(file.size) + '; at most 25 MB can be uploaded.' }); return; }
        if (file.type && TYPES.indexOf(file.type) < 0 && !/\.(jpe?g|png|webp)$/i.test(file.name)) {
          bitti({ error: 'Only JPG, PNG and WebP can be uploaded.' });
          return;
        }
        var data = new FormData();
        data.append('__RequestVerificationToken', tokenInput.value);
        data.append('file', file, file.name);
        var x = new XMLHttpRequest();
        x.open('POST', address);
        x.setRequestHeader('X-Requested-With', 'XMLHttpRequest');
        x.upload.onprogress = function (e) { if (e.lengthComputable) s.percent(Math.round(e.loaded / e.total * 90)); };
        x.onload = function () {
          var j = null;
          try { j = JSON.parse(x.responseText); } catch (e) { /* JSON not */ }
          if (x.responseURL && x.responseURL.indexOf('/admin/login') >= 0) bitti({ error: 'Your session has ended; refresh the page and sign in.' });
          else if (x.status === 200 && j && j.hash) bitti(j);
          else if (j && j.error) bitti({ error: j.error });
          else if (x.status === 413) bitti({ error: 'The file is larger than the server accepts.' });
          else if (x.status === 401 || x.status === 302 || x.status === 403) bitti({ error: 'Your session has ended or you do not have permission; refresh the page and sign in.' });
          else bitti({ error: 'Server reply vermedi (' + x.status + '); again deneyin.' });
        };
        x.onerror = function () { bitti({ error: 'Connection koptu; again deneyin.' }); };
        x.send(data);
      });
    }

    function start(files) {
      if (running || !files.length) return;
      running = true;
      if (button) button.disabled = true;
      Array.prototype.forEach.call(form.querySelectorAll('[data-media-added]'), function (g) { g.remove(); });
      list.textContent = '';
      var order = Array.prototype.map.call(files, function (d) { return { file: d, s: row(d) }; });
      var successful = 0;
      var i = 0;

      function next() {
        if (i >= order.length) return Promise.resolve();
        var is = order[i++];
        is.s.write('Loading…', 'is-running');
        return send(is.file, is.s).then(function (j) {
          if (j.hash) {
            successful++;
            is.s.percent(100);
            is.s.write('Ready', 'is-done');
            hidden(form, 'Upload.ReadyHash', j.hash);
            hidden(form, 'Upload.ReadyName', j.name || is.file.name);
          } else {
            is.s.percent(0);
            is.s.write('Not uploaded: ' + j.error, 'is-error');
            hidden(form, 'Upload.Red', is.file.name + ': ' + j.error);
          }
          return next();
        });
      }

      var isciler = [];
      for (var k = 0; k < Math.min(ESZAMANLI, order.length); k++) isciler.push(next());
      Promise.all(isciler).then(function () {
        running = false;
        if (successful > 0) {
          // The files were already sent: the form carries only the hashes.
          input.disabled = true;
          var info = el('li', 'p-media-status__row p-hint', 'Kaydediliyor…');
          list.appendChild(info);
          HTMLFormElement.prototype.submit.call(form);
        } else {
          if (button) button.disabled = false;
          input.value = '';
          list.appendChild(el('li', 'p-media-status__row p-hint', 'No file was uploaded. The reasons are above.'));
        }
      });
    }

    input.addEventListener('change', function () { start(input.files); });
    form.addEventListener('submit', function (e) {
      if (!input.files || !input.files.length || input.disabled) return; // the no-JavaScript path, or a send that already has hashes
      e.preventDefault();
      start(input.files);
    });

    if (drop) {
      ['dragenter', 'dragover'].forEach(function (t) {
        drop.addEventListener(t, function (e) { e.preventDefault(); drop.classList.add('is-over'); });
      });
      ['dragleave', 'drop'].forEach(function (t) {
        drop.addEventListener(t, function () { drop.classList.remove('is-over'); });
      });
      drop.addEventListener('drop', function (e) {
        e.preventDefault();
        if (e.dataTransfer && e.dataTransfer.files && e.dataTransfer.files.length) start(e.dataTransfer.files);
      });
    }
  }

  /* --- Focus point --- */
  function sinirla(d) {
    d = parseFloat(String(d).replace(',', '.'));
    if (isNaN(d)) return null;
    return Math.round(Math.min(1, Math.max(0, d)) * 100) / 100;
  }

  function focusSetup(k) {
    var image = k.querySelector('[data-focus-image]');
    var marker = k.querySelector('[data-focus-marker]');
    var x = k.querySelector('[data-focus-x]');
    var y = k.querySelector('[data-focus-y]');
    var center = k.querySelector('[data-focus-center]');
    var previews = k.querySelectorAll('[data-focus-preview]');
    if (!image || !x || !y) return;

    function show(px, py) {
      var position = (px * 100) + '% ' + (py * 100) + '%';
      if (marker) { marker.style.left = (px * 100) + '%'; marker.style.top = (py * 100) + '%'; }
      Array.prototype.forEach.call(previews, function (o) { o.style.objectPosition = position; });
    }

    function write(px, py) {
      x.value = String(px);
      y.value = String(py);
      show(px, py);
    }

    image.addEventListener('click', function (e) {
      var r = image.getBoundingClientRect();
      if (!r.width || !r.height) return;
      write(sinirla((e.clientX - r.left) / r.width), sinirla((e.clientY - r.top) / r.height));
    });
    image.style.cursor = 'crosshair';

    function manual() {
      var px = sinirla(x.value), py = sinirla(y.value);
      if (px !== null && py !== null) show(px, py);
    }
    x.addEventListener('input', manual);
    y.addEventListener('input', manual);

    if (center) {
      center.hidden = false;
      center.addEventListener('click', function () { write(0.5, 0.5); });
    }
  }

  function setup() {
    Array.prototype.forEach.call(document.querySelectorAll('form[data-media-upload]'), uploadSetup);
    Array.prototype.forEach.call(document.querySelectorAll('[data-focus]'), focusSetup);
  }

  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', setup); else setup();
})();
