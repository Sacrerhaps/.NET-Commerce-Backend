/* Commerce Admin panel: menu (below 820 px), theme, Guide window and confirmation dialog.
   No external library; forms also work with JS off (without the dialog there is no browser confirmation, and the server checks again). */
(function () {
  'use strict';

  /* --- Side menu: below 820 px it opens from the left; Esc, the curtain or a click on a link closes it. --- */
  function menuSetup() {
    var button = document.querySelector('.p-menu-btn');
    var side = document.getElementById('p-side');
    var curtain = document.querySelector('[data-menu-close]');
    if (!button || !side) return;

    function open(open) {
      document.body.classList.toggle('p-menu-open', open);
      button.setAttribute('aria-expanded', open ? 'true' : 'false');
      button.setAttribute('aria-label', open ? 'Close menu' : 'Open menu');
      if (curtain) curtain.hidden = !open;
      if (open) {
        var first = side.querySelector('a, button');
        if (first) first.focus();
      }
    }

    button.addEventListener('click', function () { open(!document.body.classList.contains('p-menu-open')); });
    if (curtain) curtain.addEventListener('click', function () { open(false); });
    document.addEventListener('keydown', function (e) {
      if (e.key === 'Escape' && document.body.classList.contains('p-menu-open')) {
        open(false);
        button.focus();
      }
    });
    side.addEventListener('click', function (e) {
      if (e.target.closest('a')) open(false);
    });
  }

  /* --- Theme: light/dark, the choice is stored in the browser (read by _ThemeInit). Where supported, View Transitions give a single
     cross fade (panel.css); with reduced motion or no support it is instant. When pressed repeatedly only the last transition removes p-theme-passing. --- */
  function themeSetup() {
    var button = document.querySelector('[data-theme-change]');
    if (!button) return;
    var transitionNo = 0;
    button.addEventListener('click', function () {
      var d = document.documentElement;
      var newValue = d.getAttribute('data-theme') === 'dark' ? 'light' : 'dark';
      var no = ++transitionNo;
      try { localStorage.setItem('commerceTheme', newValue); } catch (e) { /* private window */ }
      function apply() {
        if (newValue === 'dark') d.setAttribute('data-theme', 'dark'); else d.removeAttribute('data-theme');
      }
      function finish() {
        if (no === transitionNo) d.classList.remove('p-theme-passing');
      }
      var least = window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches;
      d.classList.add('p-theme-passing');
      if (least || !document.startViewTransition) {
        apply();
        requestAnimationFrame(finish);
        return;
      }
      document.startViewTransition(apply).finished.then(finish, finish);
    });
  }

  /* --- Windows: <dialog>; in an old browser without support it is shown with the open attribute. --- */
  function windowOpen(p) {
    if (typeof p.showModal === 'function') p.showModal(); else p.setAttribute('open', '');
  }
  function windowClose(p, value) {
    if (typeof p.close === 'function') p.close(value); else p.removeAttribute('open');
  }

  function guideSetup() {
    var button = document.querySelector('[data-guide-open]');
    var window = document.getElementById('p-guide');
    if (!button || !window) return;
    button.addEventListener('click', function () { windowOpen(window); });
    window.addEventListener('click', function (e) {
      if (e.target === window || e.target.closest('[data-dialog-close]')) windowClose(window);
    });
  }

  /* --- Confirmation dialog: <form data-confirmation data-confirmation-title="…" data-confirmation-summary="…" [data-back-irreversible]
         [data-confirmation-write="CONFIRM"]>. When confirmed, Confirmation=yes (or the typed text) is added to the form and it is sent;
         the server checks again with PanelPageModel.ConfirmationGiven. --- */
  function confirmationSetup() {
    var window = document.getElementById('p-confirmation');
    if (!window) return;
    var title = window.querySelector('#p-confirmation-title');
    var summary = window.querySelector('[data-confirmation-summary]');
    var back = window.querySelector('[data-confirmation-back]');
    var writeField = window.querySelector('[data-confirmation-write-field]');
    var writeText = window.querySelector('[data-confirmation-write-text]');
    var writeInput = window.querySelector('#p-confirmation-write');
    var done = window.querySelector('[data-confirmation-done]');
    var pending = null;

    function writeAudit() {
      var requested = pending && pending.form.getAttribute('data-confirmation-write');
      done.disabled = !!requested && writeInput.value.trim() !== requested;
    }
    writeInput.addEventListener('input', writeAudit);

    document.addEventListener('submit', function (e) {
      var form = e.target;
      if (!form.matches || !form.matches('form[data-confirmation]') || form.dataset.confirmationGiven === '1') return;
      e.preventDefault();
      pending = { form: form, sender: e.submitter || null };
      title.textContent = form.getAttribute('data-confirmation-title') || 'Emin misiniz?';
      summary.textContent = form.getAttribute('data-confirmation-summary') || '';
      back.hidden = !form.hasAttribute('data-back-irreversible');
      var requested = form.getAttribute('data-confirmation-write');
      writeField.hidden = !requested;
      writeText.textContent = requested || '';
      writeInput.value = '';
      writeAudit();
      // Closing with Esc does not change returnValue: a previous "done" must not stay and submit the form.
      window.returnValue = '';
      windowOpen(window);
      (requested ? writeInput : done).focus();
    });

    window.addEventListener('close', function () {
      var b = pending;
      pending = null;
      if (!b || window.returnValue !== 'done') return;
      var requested = b.form.getAttribute('data-confirmation-write');
      var input = b.form.querySelector('input[name="Confirmation"]');
      if (!input) {
        input = document.createElement('input');
        input.type = 'hidden';
        input.name = 'Confirmation';
        b.form.appendChild(input);
      }
      input.value = requested ? writeInput.value.trim() : 'yes';
      b.form.dataset.confirmationGiven = '1';
      if (typeof b.form.requestSubmit === 'function') b.form.requestSubmit(b.sender || undefined);
      else b.form.submit();
    });
  }

  /* Product tabs scroll horizontally on a narrow screen: keep the selected tab visible. */
  function tabSetup() {
    var selected = document.querySelector('.p-tabs .p-tab.is-on');
    var cubuk = selected && selected.parentNode;
    if (!cubuk || cubuk.scrollWidth <= cubuk.clientWidth) return;
    var c = cubuk.getBoundingClientRect();
    var r = selected.getBoundingClientRect();
    cubuk.scrollLeft += (r.left - c.left) - (c.width - r.width) / 2;
  }

  function setup() {
    tabSetup();
    menuSetup();
    themeSetup();
    guideSetup();
    confirmationSetup();
  }

  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', setup); else setup();
})();
