// Читает состояние видео на YouTube и выполняет команды виджета: «Нравится», перемотка, скорость, следующее видео.
(() => {
  if (globalThis.glassIslandLoaded) return;
  globalThis.glassIslandLoaded = true;

  const isMusic = location.hostname === 'music.youtube.com';
  let last = '';

  function likeButton() {
    if (isMusic) {
      return document.querySelector('ytmusic-player-bar ytmusic-like-button-renderer #button-shape-like button');
    }
    // На странице несколько копий кнопки, настоящая лежит в блоке текущего видео.
    const scope = location.pathname.startsWith('/shorts/')
      ? document.querySelector('ytd-reel-video-renderer[is-active]')
      : document.querySelector('ytd-watch-metadata');
    return scope?.querySelector('like-button-view-model button') ?? null;
  }

  function isLiked(button) {
    if (isMusic) return button.closest('ytmusic-like-button-renderer').getAttribute('like-status') === 'LIKE';
    return button.getAttribute('aria-pressed') === 'true';
  }

  function findVideo() {
    const watching = isMusic || location.pathname === '/watch' || location.pathname.startsWith('/shorts/');
    return watching ? document.querySelector('video.html5-main-video, video') : null;
  }

  function nextButton() {
    if (isMusic) return document.querySelector('ytmusic-player-bar .next-button');
    if (location.pathname.startsWith('/shorts/')) return document.querySelector('#navigation-button-down button');
    return document.querySelector('.ytp-next-button');
  }

  function read() {
    const video = findVideo();
    if (!video?.currentSrc) return null;
    const button = likeButton();
    return {
      title: navigator.mediaSession?.metadata?.title || document.title.replace(/^\(\d+\)\s*/, '').replace(/ - YouTube( Music)?$/, ''),
      playing: !video.paused && !video.ended,
      canLike: !!button && !button.disabled,
      liked: !!button && isLiked(button),
      canPip: document.pictureInPictureEnabled && video.videoWidth > 0,
      pip: document.pictureInPictureElement === video,
      rate: video.playbackRate,
    };
  }

  function report() {
    const state = read();
    const text = JSON.stringify(state);
    if (text === last) return;
    try {
      chrome.runtime.sendMessage({ youtube: state });
      last = text;
    } catch {
      clearInterval(timer); // расширение обновили или удалили, эта копия скрипта больше не нужна
    }
  }

  chrome.runtime.onMessage.addListener(message => {
    if (message.cmd === 'like') {
      likeButton()?.click();
      setTimeout(report, 400);
    } else if (message.cmd === 'pip-exit' && document.pictureInPictureElement) {
      document.exitPictureInPicture();
    } else if (message.cmd === 'next') {
      nextButton()?.click();
    } else if (message.cmd === 'seek' || message.cmd === 'rate') {
      const video = findVideo();
      if (!video) return;
      if (message.cmd === 'rate') video.playbackRate = message.value;
      else video.currentTime = Math.max(0, Math.min(video.currentTime + message.value, video.duration || Infinity));
      report();
    }
  });

  const timer = setInterval(report, 1500);
  document.addEventListener('play', report, true);
  document.addEventListener('pause', report, true);
  document.addEventListener('enterpictureinpicture', report, true);
  document.addEventListener('leavepictureinpicture', report, true);
  report();
})();
