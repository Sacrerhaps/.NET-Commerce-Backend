/* Commerce panel: a confirmation window tied to a submit button. When one form has both a save and a publish button, only publish
   asks for confirmation:
     <button type="submit" data-confirmation-needed data-confirmation-title-text="…" data-confirmation-summary-text="…" [data-back-irreversible]>Publish</button>
   When the form is submitted the pressed button is checked; if it is marked, the form's data-confirmation attributes are filled in and the
   confirmation window of panel.js opens, otherwise the form is sent as it is. Runs in the capture phase (before panel.js). The server checks again. */
(function () {
  'use strict';

  document.addEventListener('submit', function (e) {
    var form = e.target;
    if (!form || !form.matches || !form.matches('form') || form.dataset.confirmationGiven === '1') return;
    var g = e.submitter;
    var picker = g && g.getAttribute('data-confirmation-selected');
    if (g && g.hasAttribute('data-confirmation-needed') && (!picker || form.querySelector(picker))) {
      form.setAttribute('data-confirmation', '');
      form.setAttribute('data-confirmation-title', g.getAttribute('data-confirmation-title-text') || 'Emin misiniz?');
      form.setAttribute('data-confirmation-summary', g.getAttribute('data-confirmation-summary-text') || '');
      if (g.hasAttribute('data-back-irreversible')) form.setAttribute('data-back-irreversible', ''); else form.removeAttribute('data-back-irreversible');
    } else if (form.querySelector('[data-confirmation-needed]')) {
      form.removeAttribute('data-confirmation');
      form.removeAttribute('data-back-irreversible');
    }
  }, true);
})();
