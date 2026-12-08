/* Commerce panel: category tree. No external library.
   panel-sort.js orders siblings (drag, up/down, Home/End); this file adds changing the parent category:
     right button (or the right arrow key on the handle, or dragging the handle to the right): moves the item under the
       sibling above it, as its last child;
     left button (or the left arrow key, or dragging to the left): moves it up one level, right after its old parent.
   While dragging, vertical movement orders the current list; each THRESHOLD pixels of horizontal drag changes one level.
   An item moves together with its children, so a loop cannot be built on screen; the server checks again anyway.
   After every move the hidden TreeParent fields are rewritten from the tree, button states are updated and the new
   position is announced to screen readers. Saving the order works as usual; without JS the tree is submitted as is.
   Markup: <ol data-sort data-tree> containing <li data-tree-id="5" data-sort-item> + row (handle, buttons,
   <input data-tree-parent>) + <ol data-sort> for the children. */
(function () {
  'use strict';

  /* Horizontal drag distance (pixels) needed to change one level. */
  var THRESHOLD = 40;

  function items(list) {
    return Array.prototype.filter.call(list.children, function (c) { return c.hasAttribute('data-tree-id'); });
  }

  function altList(li) {
    for (var i = 0; i < li.children.length; i++) if (li.children[i].hasAttribute('data-sort')) return li.children[i];
    return null;
  }

  function parentItem(li) {
    var list = li.parentNode;
    return list && list.parentNode && list.parentNode.hasAttribute && list.parentNode.hasAttribute('data-tree-id') ? list.parentNode : null;
  }

  function name(li) {
    return li.getAttribute('data-sort-name') || '';
  }

  /* The row's own element: found before any in the nested child list (the row comes before the list). */
  function own(li, picker) {
    return li.querySelector(picker);
  }

  function refresh(tree) {
    Array.prototype.forEach.call(tree.querySelectorAll('[data-tree-id]'), function (li) {
      var parent = parentItem(li);
      var input = own(li, '[data-tree-parent]');
      if (input) input.value = parent ? parent.getAttribute('data-tree-id') : '';
      var siblings = items(li.parentNode);
      var i = siblings.indexOf(li);
      var toleft = own(li, '[data-tree-toleft]');
      var saga = own(li, '[data-tree-saga]');
      var up = own(li, '[data-sort-up]');
      var down = own(li, '[data-sort-down]');
      if (toleft) toleft.disabled = !parent;
      if (saga) saga.disabled = i <= 0;
      if (up) up.disabled = i <= 0;
      if (down) down.disabled = i === siblings.length - 1;
    });
  }

  function announcement(tree) {
    if (!tree._treeAnnouncement) {
      var d = document.createElement('div');
      d.className = 'p-sr';
      d.setAttribute('aria-live', 'polite');
      tree.parentNode.insertBefore(d, tree.nextSibling);
      tree._treeAnnouncement = d;
    }
    return tree._treeAnnouncement;
  }

  function toleft(li) {
    var parent = parentItem(li);
    if (!parent) return false;
    parent.parentNode.insertBefore(li, parent.nextSibling);
    return true;
  }

  function saga(li) {
    var siblings = items(li.parentNode);
    var i = siblings.indexOf(li);
    if (i <= 0) return false;
    var target = altList(siblings[i - 1]);
    if (!target) return false;
    target.appendChild(li);
    return true;
  }

  function tasindi(tree, li, focus) {
    refresh(tree);
    var parent = parentItem(li);
    announcement(tree).textContent = name(li) + ': ' + (parent ? 'under ' + name(parent) : 'at the top level') + ', position ' +
      (items(li.parentNode).indexOf(li) + 1) + '.';
    if (!focus || focus.disabled) focus = own(li, '[data-sort-handle]');
    if (focus) focus.focus();
  }

  function setup(tree) {
    if (tree._treeSetup) return;
    tree._treeSetup = true;

    tree.addEventListener('click', function (e) {
      var b = e.target.closest('[data-tree-toleft], [data-tree-saga]');
      if (!b || !tree.contains(b)) return;
      var li = b.closest('[data-tree-id]');
      if (li && (b.hasAttribute('data-tree-toleft') ? toleft(li) : saga(li))) tasindi(tree, li, b);
    });

    tree.addEventListener('keydown', function (e) {
      if (e.key !== 'ArrowLeft' && e.key !== 'ArrowRight') return;
      var t = e.target.closest('[data-sort-handle]');
      if (!t || !tree.contains(t)) return;
      var li = t.closest('[data-tree-id]');
      if (!li) return;
      e.preventDefault();
      if (e.key === 'ArrowLeft' ? toleft(li) : saga(li)) tasindi(tree, li, t);
    });

    // Changing the parent by dragging: pulling right while holding the handle acts like the right button, pulling left
    // like the left button. Vertical movement is handled by panel-sort.js (in the item's current list).
    tree.addEventListener('pointerdown', function (e) {
      if (e.button !== undefined && e.button !== 0) return;
      var t = e.target.closest('[data-sort-handle]');
      if (!t || !tree.contains(t)) return;
      var li = t.closest('[data-tree-id]');
      if (!li) return;
      var x0 = e.clientX;
      function hareket(ev) {
        var dx = ev.clientX - x0;
        if (dx > THRESHOLD ? saga(li) : dx < -THRESHOLD ? toleft(li) : false) {
          x0 = ev.clientX;
          tasindi(tree, li, null);
        }
      }
      function finish() {
        t.removeEventListener('pointermove', hareket);
        t.removeEventListener('pointerup', finish);
        t.removeEventListener('pointercancel', finish);
      }
      t.addEventListener('pointermove', hareket);
      t.addEventListener('pointerup', finish);
      t.addEventListener('pointercancel', finish);
    });

    // Moves among siblings (panel-sort.js) also affect the buttons.
    tree.addEventListener('sort:changed', function () { refresh(tree); });
    refresh(tree);
  }

  function allSetup() {
    Array.prototype.forEach.call(document.querySelectorAll('[data-tree]'), setup);
  }

  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', allSetup);
  else allSetup();
})();
