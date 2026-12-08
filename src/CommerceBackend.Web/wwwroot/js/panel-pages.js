/* Commerce panel: the "New page" form on the Pages screen and the "New post" form on the Blog screen. Fields show and hide by page type
   (Pages only); the address is suggested from the title (unless the address was edited by hand). With scripts off all fields are visible and the server checks everything. */
(function () {
  'use strict';

  // Turkish letters are transliterated to ASCII for the suggested address.
  var TR = { 'ç': 'c', 'ğ': 'g', 'ı': 'i', 'i̇': 'i', 'ö': 'o', 'ş': 's', 'ü': 'u', 'â': 'a', 'î': 'i', 'û': 'u' };

  function slug(text) {
    var s = (text || '').toLocaleLowerCase('tr-TR');
    s = s.replace(/[çğıöşüâîû]|i̇/g, function (h) { return TR[h] || h; });
    return s.replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '').slice(0, 64).replace(/-+$/, '');
  }

  function setup() {
    var form = document.querySelector('[data-new-page]');
    if (!form) return;
    var type = form.querySelector('[data-new-type]');
    var template = form.querySelector('[data-new-template]');
    var title = form.querySelector('[data-new-title]');
    var address = form.querySelector('[data-new-slug]');
    var slugField = form.querySelector('[data-new-slug-field]');
    var templateField = form.querySelector('[data-new-template-field]');
    var sourceField = form.querySelector('[data-new-source-field]');
    var sharedField = form.querySelector('[data-new-shared-field]');
    var manualChanged = !!(address && address.value);

    function update() {
      var shared = type.value === 'shared';
      slugField.hidden = shared;
      templateField.hidden = shared;
      sharedField.hidden = !shared;
      sourceField.hidden = shared || template.value !== 'copy';
    }

    // The Blog form has no type or start selection: only the address suggestion runs.
    if (type && template) {
      type.addEventListener('change', update);
      template.addEventListener('change', update);
      update();
    }
    if (address) address.addEventListener('input', function () { manualChanged = address.value.length > 0; });
    if (title && address) title.addEventListener('input', function () { if (!manualChanged) address.value = slug(title.value); });
  }

  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', setup); else setup();
})();
