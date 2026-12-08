/* Commerce panel: PDF upload (the "PDF" field of the page editor). No external libraries.
   The file is split into parts and sent in order to the "Document" handler (so it stays under the 30 MB request limit of IIS); the address in
   the response to the last part is written to the field. The field itself is saved with the page draft; nothing changes on the site until it is published. */
(function () {
  'use strict';

  var form = document.querySelector('[data-page-form][data-document-address]');
  if (!form) return;
  var address = form.getAttribute('data-document-address');
  var partSize = parseInt(form.getAttribute('data-document-part'), 10);
  var limit = parseInt(form.getAttribute('data-document-limit'), 10);
  var warning = parseInt(form.getAttribute('data-document-warning'), 10);
  var pending = 0;

  function mb(byteValue) { return (byteValue / 1024 / 1024).toFixed(1).replace(/\.0$/, '') + ' MB'; }

  function identity() {
    var b = new Uint8Array(16);
    window.crypto.getRandomValues(b);
    return Array.prototype.map.call(b, function (x) { return ('0' + x.toString(16)).slice(-2); }).join('');
  }

  function statusWrite(field, text, error) {
    var d = field.querySelector('[data-document-status]');
    d.hidden = !text;
    d.textContent = text || '';
    d.classList.toggle('is-error', !!error);
  }

  function pathWrite(field, path) {
    var input = field.querySelector('[data-document-path]');
    var open = field.querySelector('[data-document-open]');
    input.value = path;
    open.hidden = !path;
    if (path) open.href = path; else open.removeAttribute('href');
    input.dispatchEvent(new Event('input', { bubbles: true }));
  }

  function partSend(file, no, order, onProgress) {
    return new Promise(function (done, reject) {
      var data = new FormData();
      var token = form.querySelector('input[name="__RequestVerificationToken"]');
      data.append('__RequestVerificationToken', token ? token.value : '');
      data.append('identity', no);
      data.append('order', String(order));
      data.append('size', String(file.size));
      data.append('name', file.name);
      data.append('part', file.slice(order * partSize, (order + 1) * partSize), 'part');
      var x = new XMLHttpRequest();
      x.open('POST', address);
      x.setRequestHeader('X-Requested-With', 'XMLHttpRequest');
      x.upload.onprogress = function (e) { if (e.lengthComputable) onProgress(order * partSize + e.loaded); };
      x.onload = function () {
        var j = null;
        try { j = JSON.parse(x.responseText); } catch (e) { /* not JSON */ }
        if (x.responseURL && x.responseURL.indexOf('/admin/login') >= 0) reject('Your session has expired; reload the page and sign in again.');
        else if (x.status === 200 && j) done(j);
        else if (j && j.error) reject(j.error);
        else if (x.status === 401 || x.status === 403) reject('Your session has expired or you do not have permission; reload the page and sign in again.');
        else reject('The server did not respond (' + x.status + '); try again.');
      };
      x.onerror = function () { reject('The connection was lost; try again.'); };
      x.send(data);
    });
  }

  function upload(field, file) {
    if (file.type ? file.type !== 'application/pdf' : !/\.pdf$/i.test(file.name)) { statusWrite(field, 'Not uploaded: only PDF files can be uploaded.', true); return; }
    if (file.size === 0) { statusWrite(field, 'Not uploaded: the file is empty.', true); return; }
    if (file.size > limit) { statusWrite(field, 'Not uploaded: the file is ' + mb(file.size) + '; the maximum is ' + mb(limit) + '.', true); return; }
    var no = identity();
    var quantity = Math.ceil(file.size / partSize);
    var button = field.querySelector('.p-document-field__select');
    pending++;
    field.setAttribute('data-loading', '');
    button.setAttribute('aria-disabled', 'true');
    statusWrite(field, 'Uploading… 0%');

    function next(order) {
      return partSend(file, no, order, function (sent) {
        statusWrite(field, 'Uploading… ' + Math.min(99, Math.round(sent / file.size * 100)) + '%');
      }).then(function (j) {
        if (j.path) return j;
        if (order + 1 >= quantity) throw 'The server did not save the file; try again.';
        return next(order + 1);
      });
    }

    next(0).then(function (j) {
      pathWrite(field, j.path);
      statusWrite(field, 'Uploaded (' + j.size + '). Publish the page to make it visible on the site.' +
        (file.size > warning ? ' The file is large: it downloads slowly on a phone, shrink it if you can.' : ''));
    }, function (reason) {
      statusWrite(field, 'Not uploaded: ' + (typeof reason === 'string' ? reason : 'unexpected error; try again.'), true);
    }).then(function () {
      pending--;
      field.removeAttribute('data-loading');
      button.removeAttribute('aria-disabled');
    });
  }

  form.addEventListener('change', function (e) {
    if (!e.target.matches('[data-document-file]')) return;
    var field = e.target.closest('[data-document-field]');
    var file = e.target.files[0];
    e.target.value = '';
    if (file && !field.hasAttribute('data-loading')) upload(field, file);
  });

  form.addEventListener('click', function (e) {
    if (!e.target.closest) return;
    if (e.target.closest('[data-loading] .p-document-field__select')) { e.preventDefault(); return; }
    var clear = e.target.closest('[data-document-clear]');
    if (!clear) return;
    var field = clear.closest('[data-document-field]');
    if (field.hasAttribute('data-loading')) return;
    pathWrite(field, '');
    statusWrite(field, '');
  });

  /* Saving while an upload is running would leave the PDF field empty. */
  form.addEventListener('submit', function (e) {
    if (pending === 0) return;
    e.preventDefault();
    e.stopImmediatePropagation();
    window.alert('A PDF upload is in progress; save when it finishes.');
  }, true);
})();
