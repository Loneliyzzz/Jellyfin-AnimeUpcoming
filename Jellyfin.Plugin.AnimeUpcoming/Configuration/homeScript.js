/*
 * Anime home cards: loaded on Jellyfin's home screen through JavaScript Injector.
 *
 * - Relabels the badge on "Recently Aired Anime" cards from UPCOMING to AIRED.
 * - Makes the cards of that row and of Anime Calendar's "Upcoming Anime" row clickable: a click
 *   opens the Discover page's detail panel (trailer, cast, request) in a full-screen frame.
 *
 * Both rows are drawn by Home Screen Sections' own upcoming-card code, which puts no item data in
 * the page. So the plugins append a marker to each poster URL (#au&id=... or #au&air=...&q=...);
 * browsers ignore the fragment when loading the image, and this script reads it back.
 */
(function () {
  'use strict';
  if (window.__animeHomeCards) { return; }
  window.__animeHomeCards = true;

  // Jellyfin may run under a base path (e.g. /jellyfin/web/...): everything before /web/ is the base.
  var BASE = (location.pathname.split('/web/')[0] || '').replace(/\/$/, '');
  var BADGE = { aired: 'Aired', sub: 'Sub', dub: 'Dub', raw: 'Raw' };

  var style = document.createElement('style');
  style.textContent =
    '.au-card, .au-card .cardImageContainer, .au-card .textActionButton { cursor: pointer !important; }' +
    '.au-card .cardScalable { transition: transform .2s ease, box-shadow .2s ease; }' +
    '.au-card:hover .cardScalable { transform: translateY(-3px); box-shadow: 0 10px 22px rgba(0,0,0,.45); }' +
    '.au-card .upcomingShowCard[data-au-badge]:before { content: attr(data-au-badge); }' +
    '.au-card .upcomingShowCard.au-aired:before { background-color: rgb(29 78 216 / .92); }' +
    '.au-card .upcomingShowCard.au-sub:before { background-color: rgb(30 58 138 / .92); }' +
    '.au-card .upcomingShowCard.au-dub:before { background-color: rgb(107 33 168 / .92); }' +
    '.au-card .upcomingShowCard.au-raw:before { background-color: rgb(82 82 91 / .92); }' +
    '.au-frame { position: fixed; inset: 0; width: 100%; height: 100%; border: 0; z-index: 99999;' +
    '  background: transparent; color-scheme: normal; }';
  document.head.appendChild(style);

  function marker(card) {
    var img = card.querySelector('.cardImageContainer');
    var bg = img ? (img.style.backgroundImage || '') : '';
    var at = bg.indexOf('#au');
    if (at < 0) { return null; }
    try {
      return new URLSearchParams(bg.slice(at + 1).replace(/["')]+$/, ''));
    } catch (e) {
      return null;
    }
  }

  function decorate() {
    var cards = document.querySelectorAll('.upcoming-show-card:not([data-au-seen])');
    for (var i = 0; i < cards.length; i++) {
      var card = cards[i];
      card.setAttribute('data-au-seen', '1');
      var m = marker(card);
      if (!m) { continue; }

      card.classList.add('au-card');
      var air = (m.get('air') || '').toLowerCase();
      var box = card.querySelector('.upcomingShowCard');
      if (air && box) {
        box.setAttribute('data-au-badge', BADGE[air] || air);
        box.classList.add('au-' + air);
      }
    }
  }

  var frame = null, savedOverflow = '';

  function open(m) {
    if (frame) { return; }
    var qs = 'embed=1';
    if (m.get('id')) {
      qs += '&id=' + encodeURIComponent(m.get('id'));
    } else {
      m.getAll('q').forEach(function (q) { qs += '&q=' + encodeURIComponent(q); });
    }

    frame = document.createElement('iframe');
    frame.className = 'au-frame';
    frame.title = 'Anime details';
    frame.setAttribute('allow', 'autoplay; encrypted-media; picture-in-picture; fullscreen');
    frame.src = BASE + '/AnimeUpcoming/Discover?' + qs;
    frame.addEventListener('load', function () { try { frame.focus(); } catch (e) { /* ignore */ } });

    savedOverflow = document.documentElement.style.overflow;
    document.documentElement.style.overflow = 'hidden';
    document.body.appendChild(frame);
  }

  function close() {
    if (!frame) { return; }
    frame.remove();
    frame = null;
    document.documentElement.style.overflow = savedOverflow;
  }

  // The panel asks to be closed once its own closing animation has finished.
  window.addEventListener('message', function (e) {
    if (e.origin === location.origin && e.data && e.data.source === 'anime-discover' && e.data.type === 'close') {
      close();
    }
  });

  // Leaving the home screen (back button, navigation) takes the panel with it.
  window.addEventListener('hashchange', close);
  window.addEventListener('popstate', close);

  document.addEventListener('click', function (e) {
    var card = e.target.closest && e.target.closest('.au-card');
    if (!card) { return; }
    var m = marker(card);
    if (!m) { return; }
    e.preventDefault();
    e.stopPropagation();
    open(m);
  }, true);

  // Home Screen Sections draws rows as they load and again on every visit to the home screen.
  var pending = null;
  new MutationObserver(function () {
    if (pending) { return; }
    pending = setTimeout(function () { pending = null; decorate(); }, 150);
  }).observe(document.documentElement, { childList: true, subtree: true });
  decorate();
})();
