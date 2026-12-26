// Мост между вкладками и виджетом. Виджету передаются только вкладки со звуком и открытые видео YouTube.
const HOST = 'com.glassisland.host';
const YOUTUBE = ['https://www.youtube.com/*', 'https://music.youtube.com/*'];

const youtube = new Map(); // id вкладки -> состояние от youtube.js
let port = null;
let lastSent = '';
let sendTimer = 0;
let pipTarget = null; // вкладка, которую виджет выбрал для «картинки в картинке»

function browserName() {
  const ua = navigator.userAgent;
  if (navigator.brave) return 'Brave';
  if (ua.includes('Edg/')) return 'Edge';
  if (ua.includes('OPR/')) return 'Opera';
  if (ua.includes('YaBrowser/')) return 'Яндекс Браузер';
  return 'Chrome';
}

function connect() {
  if (port) return;
  // Открытое соединение не даёт браузеру усыпить этот скрипт.
  const opened = chrome.runtime.connectNative(HOST);
  port = opened;
  opened.onMessage.addListener(onCommand);
  opened.onDisconnect.addListener(() => {
    // Чтение lastError обязательно, иначе браузер запишет ошибку. Повторит попытку будильник.
    void chrome.runtime.lastError;
    if (port === opened) port = null;
    lastSent = '';
  });
}

async function onCommand(message) {
  try {
    if (message.cmd === 'hello') {
      lastSent = '';
      scheduleSend();
    } else if (message.cmd === 'focus') {
      const tab = await chrome.tabs.update(message.tabId, { active: true });
      await chrome.windows.update(tab.windowId, { focused: true });
    } else if (['like', 'pip-exit', 'seek', 'rate', 'next'].includes(message.cmd)) {
      await chrome.tabs.sendMessage(message.tabId, { cmd: message.cmd, value: message.value });
    } else if (message.cmd === 'pip') {
      // Браузер открывает «картинку в картинке» только в ответ на действие человека. Команда виджета
      // им не считается, а сочетание клавиш считается: виджет нажмёт его, получив этот ответ.
      const key = (await chrome.commands.getAll()).find(c => c.name === 'pip')?.shortcut ?? '';
      pipTarget = key ? message.tabId : null;
      port?.postMessage({ type: 'pip-key', key });
    }
  } catch (error) {
    console.warn('Команда не выполнена, вкладка могла закрыться:', error.message);
  }
}

// Выполняется на странице YouTube.
async function togglePip() {
  if (document.pictureInPictureElement) {
    await document.exitPictureInPicture();
    return '';
  }
  const video = document.querySelector('video.html5-main-video, video');
  if (!video?.videoWidth) return 'На этой вкладке нет видео';
  try {
    await video.requestPictureInPicture();
    return '';
  } catch (error) {
    return error.message;
  }
}

chrome.commands.onCommand.addListener((command, activeTab) => {
  if (command !== 'pip') return;
  const playing = [...youtube].find(([, state]) => state.pip) ?? [...youtube].find(([, state]) => state.playing);
  const tabId = pipTarget ?? playing?.[0] ?? activeTab?.id;
  pipTarget = null;
  if (tabId === undefined) return;
  // Без await до этого вызова: иначе браузер забудет, что было нажатие.
  chrome.scripting.executeScript({ target: { tabId }, func: togglePip })
    .then(([frame]) => frame.result, error => error.message)
    .then(error => port?.postMessage({ type: 'pip-result', error: error ?? '' }));
});

function scheduleSend() {
  clearTimeout(sendTimer);
  sendTimer = setTimeout(sendTabs, 150);
}

async function sendTabs() {
  if (!port) return;
  const tabs = (await chrome.tabs.query({}))
    .filter(tab => tab.audible || youtube.has(tab.id))
    .map(tab => ({
      id: tab.id,
      title: tab.title ?? '',
      host: hostOf(tab.url),
      audible: !!tab.audible,
      youtube: youtube.get(tab.id) ?? null,
    }));
  const message = { type: 'tabs', browser: browserName(), tabs };
  const text = JSON.stringify(message);
  if (text === lastSent || !port) return;
  lastSent = text;
  port.postMessage(message);
}

function hostOf(url) {
  try { return new URL(url).hostname; } catch { return ''; }
}

// Вкладки YouTube, открытые до установки расширения, скрипт сами не получат.
async function adoptOpenTabs() {
  for (const tab of await chrome.tabs.query({ url: YOUTUBE })) {
    try {
      await chrome.scripting.executeScript({ target: { tabId: tab.id }, files: ['youtube.js'] });
    } catch (error) {
      console.warn('Вкладка недоступна:', error.message);
    }
  }
}

chrome.runtime.onMessage.addListener((message, sender) => {
  if (!sender.tab) return;
  if (message.youtube) youtube.set(sender.tab.id, message.youtube);
  else youtube.delete(sender.tab.id);
  connect();
  scheduleSend();
});

chrome.tabs.onUpdated.addListener((tabId, change) => {
  if (change.audible !== undefined || change.title !== undefined) scheduleSend();
  if (change.audible) connect();
});
chrome.tabs.onRemoved.addListener(tabId => {
  youtube.delete(tabId);
  scheduleSend();
});

chrome.alarms.create('reconnect', { periodInMinutes: 1 });
chrome.alarms.onAlarm.addListener(connect);
chrome.runtime.onStartup.addListener(connect);
chrome.runtime.onInstalled.addListener(adoptOpenTabs);
connect();
