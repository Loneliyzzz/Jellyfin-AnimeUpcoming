/*
 * Anime home cards: loaded on Jellyfin's home screen through JavaScript Injector.
 *
 * - Relabels the badge on "Recently Aired Anime" cards from UPCOMING to AIRED.
 * - Makes the cards of that row and of Anime Calendar's "Upcoming Anime" row clickable: a show
 *   that's in the user's library opens its Jellyfin page (the season's, when the title names one);
 *   anything else opens the Discover page's detail panel (trailer, cast, request) in a full-screen frame.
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
    // The same badges in pure CSS, keyed on the marker wherever the lazy loader has put the poster
    // URL (inline style, or data-src while off-screen), so a card is labelled correctly from the
    // moment it's drawn, without waiting for the script to reach it.
    '.upcomingShowCard:has(> .cardImageContainer[style*="air=aired"]):before { content: \"Aired\"; background-color: rgb(29 78 216 / .92); }' +
    '.upcomingShowCard:has(> .cardImageContainer[data-src*="air=aired"]):before { content: \"Aired\"; background-color: rgb(29 78 216 / .92); }' +
    '.upcomingShowCard:has(> .cardImageContainer[style*="air=sub"]):before { content: \"Sub\"; background-color: rgb(30 58 138 / .92); }' +
    '.upcomingShowCard:has(> .cardImageContainer[data-src*="air=sub"]):before { content: \"Sub\"; background-color: rgb(30 58 138 / .92); }' +
    '.upcomingShowCard:has(> .cardImageContainer[style*="air=dub"]):before { content: \"Dub\"; background-color: rgb(107 33 168 / .92); }' +
    '.upcomingShowCard:has(> .cardImageContainer[data-src*="air=dub"]):before { content: \"Dub\"; background-color: rgb(107 33 168 / .92); }' +
    '.upcomingShowCard:has(> .cardImageContainer[style*="air=raw"]):before { content: \"Raw\"; background-color: rgb(82 82 91 / .92); }' +
    '.upcomingShowCard:has(> .cardImageContainer[data-src*="air=raw"]):before { content: \"Raw\"; background-color: rgb(82 82 91 / .92); }' +
    '.au-card.au-busy, .au-card.au-busy * { cursor: progress !important; }' +
    '.au-card.au-busy .cardScalable { opacity: .7; transition: opacity .2s ease; }' +
    '.au-frame { position: fixed; inset: 0; width: 100%; height: 100%; border: 0; z-index: 99999;' +
    '  background: transparent; color-scheme: normal; }';
  document.head.appendChild(style);

  // The poster URL is in the inline background-image, or - while Jellyfin's lazy image loader
  // has the card off-screen - in data-src with the background set to none (imageLoader's
  // emptyImageElement). Rows are inserted hidden and phones show few cards at once, so a card
  // can be in either state at any time: check both, every time.
  function marker(card) {
    var img = card.querySelector('.cardImageContainer');
    if (!img) { return null; }
    var sources = [img.style.backgroundImage || '', img.getAttribute('data-src') || ''];
    for (var i = 0; i < sources.length; i++) {
      var at = sources[i].indexOf('#au');
      if (at < 0) { continue; }
      try {
        return new URLSearchParams(sources[i].slice(at + 1).replace(/["')\s]+$/, ''));
      } catch (e) {
        return null;
      }
    }
    return null;
  }

  function decorate() {
    var cards = document.querySelectorAll('.upcoming-show-card:not(.au-card)');
    for (var i = 0; i < cards.length; i++) {
      var card = cards[i];
      var m = marker(card);
      if (!m) { continue; }   // not one of ours, or not readable yet: looked at again on the next change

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

  // In the library? Asked as the signed-in user (ApiClient adds their token), so only libraries
  // they can see count. Found items are remembered for the visit; misses for a minute, since a
  // show may be added at any time.
  var found = {}, missedAt = {};

  function libraryMatch(id) {
    if (found[id]) { return Promise.resolve(found[id]); }
    if (missedAt[id] && Date.now() - missedAt[id] < 60000) { return Promise.resolve(null); }
    var api = window.ApiClient;
    if (!api || !api.getUrl || !api.getJSON) { return Promise.resolve(null); }

    var request = api.getJSON(api.getUrl('AnimeUpcoming/LibraryMatch', { id: id })).then(function (r) {
      if (r && r.found && r.id) { found[id] = r; return r; }
      missedAt[id] = Date.now();
      return null;
    }, function () { return null; });

    // Never leave a click hanging: after a few seconds show the panel instead.
    var timeout = new Promise(function (resolve) { setTimeout(function () { resolve(null); }, 5000); });
    return Promise.race([request, timeout]);
  }

  function showItem(itemId) {
    var api = window.ApiClient;
    var serverId = api && api.serverId ? api.serverId() : '';
    var router = window.Emby && window.Emby.Page;
    if (router && typeof router.showItem === 'function') {
      try { router.showItem(itemId, serverId); return; } catch (e) { /* fall through */ }
    }
    location.hash = '#/details?id=' + encodeURIComponent(itemId) + (serverId ? '&serverId=' + encodeURIComponent(serverId) : '');
  }

  // A show by AniList id: its Jellyfin page when it's in the library, else the detail panel.
  // Resolves true when it went to the library.
  function openShow(id) {
    id = String(id);
    return libraryMatch(id).then(function (r) {
      if (r) { showItem(r.id); return true; }
      open(new URLSearchParams('id=' + encodeURIComponent(id)));
      return false;
    });
  }

  // For Anime Calendar's page, which runs in a Custom Tab frame on the same origin: it calls these
  // through window.parent, so its clicks behave like the home rows' and the panel covers the whole
  // window rather than just the tab.
  window.AnimeHome = {
    match: function (id) { return libraryMatch(String(id)); },
    openShow: openShow
  };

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
    var card = e.target.closest && e.target.closest('.upcoming-show-card');
    if (!card) { return; }
    var m = marker(card);
    if (!m) { return; }
    e.preventDefault();
    e.stopPropagation();

    var id = m.get('id');
    if (!id) { open(m); return; }
    if (card.classList.contains('au-busy')) { return; }

    card.classList.add('au-busy');
    openShow(id).then(function () { card.classList.remove('au-busy'); });
  }, true);

  // Home Screen Sections draws rows as they load and again on every visit to the home screen.
  var pending = null;
  new MutationObserver(function () {
    if (pending) { return; }
    pending = setTimeout(function () { pending = null; decorate(); }, 150);
  }).observe(document.documentElement, {
    childList: true, subtree: true, attributes: true, attributeFilter: ['style', 'data-src']
  });
  decorate();
  if (window.console) { console.info('[anime-home] home card script loaded'); }
})();
