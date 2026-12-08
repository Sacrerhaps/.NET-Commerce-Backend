/* Panel scripts for the product screens: list selection, price excluding VAT, withdrawal justification, unpublish target,
   SEO counter and search preview. All optional: with JS off the forms work the same and the server checks every rule. */
(function () {
  'use strict';

  function all(root, picker) { return Array.prototype.slice.call(root.querySelectorAll(picker)); }

  /* --- Product list: "all on this page", selected count; the "selected" button is disabled when nothing is selected. --- */
  function selectionSetup(form) {
    var boxes = all(form, 'input[data-selection]');
    var allField = form.querySelector('[data-selection-all-field]');
    var allBox = form.querySelector('[data-selection-all]');
    var counter = form.querySelector('[data-selection-counter]');
    var button = form.querySelector('[data-selection-button]');
    if (!boxes.length) return;
    if (allField) allField.hidden = false;

    function refresh() {
      var n = boxes.filter(function (k) { return k.checked; }).length;
      if (counter) counter.textContent = n ? n + ' product selected' : '';
      if (button) button.disabled = n === 0;
      if (allBox) {
        allBox.checked = n === boxes.length;
        allBox.indeterminate = n > 0 && n < boxes.length;
      }
    }
    boxes.forEach(function (k) { k.addEventListener('change', refresh); });
    if (allBox) allBox.addEventListener('change', function () {
      boxes.forEach(function (k) { k.checked = allBox.checked; });
      refresh();
    });
    refresh();
  }

  /* --- Amount reading: same rule as the server-side AmountText ("1.234,56", "1234,56", "1234.56"). --- */
  function amount(text) {
    var s = String(text || '').replace(/[\s₺% ]/g, '').replace(/^TL|TL$/i, '');
    if (!s) return 0;
    var n = s.lastIndexOf('.'), v = s.lastIndexOf(',');
    if (n >= 0 && v >= 0) {
      var decimalAt = Math.max(n, v);
      var thousands = decimalAt === n ? ',' : '.';
      s = s.slice(0, decimalAt).split(thousands).join('') + '.' + s.slice(decimalAt + 1);
    } else if (v >= 0) {
      s = s.replace(',', '.');
    } else if (n >= 0) {
      var p = s.split('.');
      if (p.slice(1).every(function (x) { return x.length === 3; })) s = p.join('');
    }
    var d = Number(s);
    return isFinite(d) ? d : NaN;
  }

  var tl = new Intl.NumberFormat('tr-TR', { minimumFractionDigits: 2, maximumFractionDigits: 2 });

  /* --- Price excluding VAT: for each row (a variant or the first variant), from price and rate, rounded to two decimals like MoneyMath. --- */
  function vatSetup(form) {
    all(form, '[data-net]').forEach(function (output) {
      var scope = output.closest('.p-variant, fieldset') || form;
      var price = scope.querySelector('[data-price]');
      var vat = scope.querySelector('[data-vat]');
      if (!price || !vat) return;
      function calculate() {
        if (!price.value.trim()) { output.textContent = '—'; return; }
        var f = amount(price.value), k = amount(vat.value);
        if (isNaN(f) || isNaN(k) || f < 0 || k < 0) { output.textContent = '—'; return; }
        var net = Math.round((f / (1 + k / 100)) * 100 + Number.EPSILON) / 100;
        output.textContent = '₺' + tl.format(net);
      }
      price.addEventListener('input', calculate);
      vat.addEventListener('change', calculate);
      calculate();
    });
  }

  /* --- Field shown when a box is checked (withdrawal exception, then justification). --- */
  function showSetup(box) {
    var target = document.querySelector(box.getAttribute('data-show'));
    if (!target) return;
    function refresh() { target.hidden = !box.checked; }
    box.addEventListener('change', refresh);
    refresh();
  }

  /* --- Unpublish: typing an address selects the "Another address" option. --- */
  function targetSetup(radio) {
    var input = radio.form && radio.form.querySelector('input[name="TargetAddress"]');
    if (!input) return;
    input.addEventListener('input', function () { if (input.value.trim()) radio.checked = true; });
  }

  /* --- SEO: character counter and preview; an empty field shows the automatic value faded. --- */
  function seoSetup(form) {
    var title = form.querySelector('[data-seo-title]');
    var description = form.querySelector('[data-seo-description]');
    var extra = form.getAttribute('data-site-suffix') || '';
    var oTitle = document.querySelector('[data-preview-title]');
    var oDescription = document.querySelector('[data-preview-description]');
    var sTitle = form.querySelector('[data-counter="title"]');
    var sDescription = form.querySelector('[data-counter="description"]');
    if (!title || !description) return;

    function shorten(m, limit) {
      if (m.length <= limit) return m;
      var cut = m.lastIndexOf(' ', limit - 1);
      return (cut > limit / 2 ? m.slice(0, cut) : m.slice(0, limit - 1)).replace(/[ ,;:]+$/, '') + '…';
    }
    function counter(el, text, length) {
      if (!el) return;
      var suggestion = Number(el.getAttribute('data-suggestion'));
      el.textContent = text + ' ' + length + ' / ' + suggestion + ' characters' + (length > suggestion ? ' · may be shortened in search results' : '');
      el.classList.toggle('is-long', length > suggestion);
    }
    function refresh() {
      var b = title.value.trim(), a = description.value.trim();
      var fullB = (b || title.getAttribute('data-automatic')) + extra;
      var fullA = a || description.getAttribute('data-automatic');
      if (oTitle) { oTitle.textContent = shorten(fullB, 60); oTitle.classList.toggle('is-automatic', !b); }
      if (oDescription) { oDescription.textContent = shorten(fullA, 160); oDescription.classList.toggle('is-automatic', !a); }
      counter(sTitle, b ? 'Page title' : 'Automatic title', fullB.length);
      counter(sDescription, a ? 'Description' : 'Automatic description', fullA.length);
    }
    title.addEventListener('input', refresh);
    description.addEventListener('input', refresh);
    refresh();
  }

  function setup() {
    all(document, 'form[data-product-selection]').forEach(selectionSetup);
    all(document, 'form[data-vat-account]').forEach(vatSetup);
    all(document, 'input[data-show]').forEach(showSetup);
    all(document, 'input[data-target-address]').forEach(targetSetup);
    all(document, 'form[data-seo]').forEach(seoSetup);
  }

  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', setup); else setup();
})();
