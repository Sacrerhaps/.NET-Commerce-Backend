/* Commerce panel: page preview. The page reloads when a version is picked; the device buttons change the width of the frame
   (phone view: 390 px). With scripts off the "Show" button is available for the version and the frame stays full width. */
(function () {
  'use strict';

  function setup() {
    var root = document.querySelector('[data-preview]');
    if (!root) return;
    var picker = root.querySelector('[data-preview-version]');
    var frame = root.querySelector('[data-preview-frame]');
    if (picker) picker.addEventListener('change', function () { picker.form.submit(); });
    Array.prototype.forEach.call(root.querySelectorAll('[data-device]'), function (d) {
      d.addEventListener('click', function () {
        if (frame) frame.style.width = d.getAttribute('data-device');
        Array.prototype.forEach.call(root.querySelectorAll('[data-device]'), function (x) {
          x.setAttribute('aria-pressed', x === d ? 'true' : 'false');
        });
      });
    });
  }

  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', setup); else setup();
})();
