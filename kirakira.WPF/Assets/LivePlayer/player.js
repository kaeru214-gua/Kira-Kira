(function () {
  'use strict';

  var params = new URLSearchParams(location.search);
  var room = String(params.get('room') || '');

  var video = document.getElementById('player');
  var chatList = document.getElementById('chat-list');
  var chatState = document.getElementById('chat-state');
  var loginState = document.getElementById('login-state');
  var stageState = document.getElementById('stage-state');
  var roomTitle = document.getElementById('room-title');
  var empty = document.getElementById('stage-empty');
  var emptySub = document.getElementById('empty-sub');
  var input = document.getElementById('chat-input');
  var sendButton = document.getElementById('send');
  var sendState = document.getElementById('send-state');
  var danmakuLayer = document.getElementById('danmaku-layer');
  var playButton = document.getElementById('play');
  var muteButton = document.getElementById('mute');
  var volume = document.getElementById('volume');
  var quality = document.getElementById('quality');
  var clipTimeline = document.getElementById('clip-timeline');
  var clipStart = document.getElementById('clip-start');
  var clipEnd = document.getElementById('clip-end');
  var clipPlayhead = document.getElementById('clip-playhead');
  var clipRange = document.getElementById('clip-range');
  var clipStatus = document.getElementById('clip-status');
  var clipExport = document.getElementById('clip-export');
  var clipAdd = document.getElementById('clip-add');
  var clipList = document.getElementById('clip-list');
  var clipClose = document.getElementById('clip-close');
  var chatStats = document.getElementById('chat-stats');
  var pureExit = document.getElementById('pure-exit');
  var clipItems = [];
  var danmakuCount = 0;
  var scTotal = 0;
  var clipDuration = 0;
  var clipPollTimer = null;
  var emojiBtn = document.getElementById('emoji-btn');
  var emojiPanel = document.getElementById('emoji-panel');
  var emojiTabs = document.getElementById('emoji-tabs');
  var emojiGrid = document.getElementById('emoji-grid');
  var wheelToggle = document.getElementById('wheel-toggle');
  var wheelPanel = document.getElementById('wheel-panel');
  var wheelStatus = document.getElementById('wheel-status');
  var emojiPacks = [];
  var activeEmojiPack = 0;
  var wheelPoll = null;

  var player = null;
  var hlsPlayer = null;
  var dvrMode = false;
  var dvrReady = false;
  var dvrDuration = 0;
  var retryTimer = null;
  var stopped = false;
  var lineCount = 0;
  var currentQn = 0;
  var flyEnabled = true;
  var autoScroll = true;
  var lastDmText = '';
  var lastDmAt = 0;
  var sendReadyAt = 0;
  var sendQueue = [];
  var sending = false;
  var autoMode = true;
  var connectedAt = 0;
  var stallHits = [];
  var lastDowngradeAt = 0;

  var dm = { size: 22, opacity: 100, speed: 9, area: 'full', color: '#ffffff', stroke: 1, noOverlap: true, special: true, scSide: 'left', scOpacity: 85 };
  try {
    var savedDm = JSON.parse(localStorage.getItem('gekota_dm') || 'null');
    if (savedDm && typeof savedDm === 'object') {
      dm.size = Number(savedDm.size) || dm.size;
      dm.opacity = Number(savedDm.opacity) || dm.opacity;
      dm.speed = Number(savedDm.speed) || dm.speed;
      dm.area = savedDm.area || dm.area;
      dm.color = savedDm.color || dm.color;
      dm.stroke = savedDm.stroke === 0 ? 0 : 1;
      dm.noOverlap = savedDm.noOverlap !== false;
      dm.special = savedDm.special !== false;
      dm.scSide = savedDm.scSide === 'right' ? 'right' : 'left';
      dm.scOpacity = Number(savedDm.scOpacity) || 85;
    }
  } catch (e) { }

  try {
    var savedVolume = localStorage.getItem('gekota_volume');
    if (savedVolume !== null) video.volume = Math.max(0, Math.min(1, Number(savedVolume)));
    video.muted = localStorage.getItem('gekota_muted') === '1';
  } catch (e) { }
  volume.value = String(video.volume);
  muteButton.textContent = video.muted ? '🔇' : '🔊';

  function savePlaybackSettings() {
    try {
      localStorage.setItem('gekota_volume', String(video.volume));
      localStorage.setItem('gekota_muted', video.muted ? '1' : '0');
    } catch (e) { }
  }

  function applyDmSettings() {
    danmakuLayer.style.setProperty('--dm-size', dm.size + 'px');
    danmakuLayer.style.setProperty('--dm-opacity', String(dm.opacity / 100));
    danmakuLayer.style.setProperty('--dm-color', dm.color);
    danmakuLayer.style.setProperty('--sc-opacity', String(dm.scOpacity / 100));
    danmakuLayer.style.setProperty('--dm-shadow',
      dm.stroke ? '0 1px 2px #000, 0 0 6px #000' : 'none');
    try { localStorage.setItem('gekota_dm', JSON.stringify(dm)); } catch (e) { }
  }
  applyDmSettings();

  function setStageState(text) {
    stageState.textContent = text || '';
  }

  function showError(text) {
    empty.hidden = false;
    emptySub.textContent = text || '';
    setStageState('未连接');
  }

  function hideError() {
    empty.hidden = true;
  }

  function updateChatStats() {
    if (!chatStats) return;
    chatStats.textContent = '弹幕 ' + danmakuCount + (scTotal > 0 ? ' · SC ¥' + scTotal : '');
  }

  function addChat(uname, text, sys) {
    if (!sys) {
      danmakuCount++;
      updateChatStats();
    }
    var line = document.createElement('div');
    line.className = 'chat-line' + (sys ? ' chat-sys' : '');
    if (!sys && uname) {
      var u = document.createElement('span');
      u.className = 'chat-uname';
      u.textContent = uname + '：';
      line.appendChild(u);
    }
    line.appendChild(document.createTextNode(text || ''));
    var stick = autoScroll && chatList.scrollTop + chatList.clientHeight >= chatList.scrollHeight - 30;
    chatList.appendChild(line);
    lineCount++;
    while (lineCount > 120 && chatList.firstChild) {
      chatList.removeChild(chatList.firstChild);
      lineCount--;
    }
    if (stick) chatList.scrollTop = chatList.scrollHeight;
  }

  function flyDanmaku(text) {
    if (!flyEnabled || !text) return;
    var el = document.createElement('div');
    el.className = 'dm';
    el.textContent = text;
    var duration = dm.speed + Math.random() * 2;
    var top;
    if (dm.noOverlap) {
      var now = Date.now();
      var lane = -1;
      for (var i = 0; i < 12; i++) {
        if (!laneUntil[i] || laneUntil[i] <= now) { lane = i; break; }
      }
      if (lane < 0) return;
      laneUntil[lane] = now + duration * 1000;
      if (dm.area === 'top') top = 4 + lane * 3;
      else if (dm.area === 'bottom') top = 36 + lane * 4;
      else top = 6 + lane * 7;
      top = Math.min(88, top);
    } else {
      if (dm.area === 'top') top = 6 + Math.random() * 30;
      else if (dm.area === 'bottom') top = 38 + Math.random() * 32;
      else top = 8 + Math.random() * 62;
    }
    el.style.top = top + '%';
    el.style.animationDuration = duration + 's';
    el.addEventListener('animationend', function () { el.remove(); });
    danmakuLayer.appendChild(el);
  }

  var laneUntil = [];

  function getScStack() {
    var stack = document.getElementById("sc-stack");
    if (!stack) {
      stack = document.createElement("div");
      stack.id = "sc-stack";
      stack.className = "sc-stack";
      danmakuLayer.appendChild(stack);
    }
    stack.classList.toggle("right", dm.scSide === "right");
    return stack;
  }

  function showSpecialDanmaku(uname, text, price, keepTime) {
    if (!dm.special || !text) return;
    var box = document.createElement("div");
    box.className = "sc-live";
    var head = document.createElement("div");
    head.className = "sc-live-head";
    head.textContent = (uname || "SC") + (price > 0 ? " · ¥" + price : "");
    var body = document.createElement("div");
    body.className = "sc-live-body";
    body.textContent = text;
    box.appendChild(head);
    box.appendChild(body);
    getScStack().appendChild(box);
    var seconds = Number(keepTime) > 0 ? Number(keepTime) : 12;
    setTimeout(function () { box.remove(); }, seconds * 1000);
  }

  function destroyPlayer() {
    if (retryTimer) {
      clearTimeout(retryTimer);
      retryTimer = null;
    }
    if (player) {
      try { player.pause(); player.unload(); player.detachMediaElement(); } catch (e) { }
      player = null;
    }
    if (hlsPlayer) {
      try { hlsPlayer.destroy(); } catch (e) { }
      hlsPlayer = null;
    }
    try { video.removeAttribute('src'); video.load(); } catch (e) { }
  }

  function connectDvr() {
    if (typeof Hls === 'undefined') {
      showError('hls.js 没有加载');
      return;
    }
    setStageState('DVR 回看中…');
    hlsPlayer = new Hls({
      enableWorker: true,
      lowLatencyMode: false,
      startPosition: +clipStart.value,
      backBufferLength: 300,
      maxBufferLength: 60
    });
    hlsPlayer.loadSource('/dvr/' + encodeURIComponent(room) + '/index.m3u8?t=' + Date.now());
    hlsPlayer.attachMedia(video);
    hlsPlayer.on(Hls.Events.MANIFEST_PARSED, function () {
      hideError();
      setStageState('DVR 回看中');
      var p = video.play();
      if (p && typeof p.catch === 'function') p.catch(function () { });
    });
    hlsPlayer.on(Hls.Events.ERROR, function (event, data) {
      if (!data || !data.fatal) return;
      if (dvrMode) {
        // DVR 还没写出第一个分片时重试，不退出回看模式。
        setStageState('DVR 正在准备…');
        setTimeout(function () { if (dvrMode) { destroyPlayer(); connectDvr(); } }, 4000);
      }
    });
  }

  function connect() {
    destroyPlayer();
    hideError();
    if (dvrMode) {
      connectDvr();
      return;
    }
    if (!room) {
      showError('没有房间号');
      return;
    }
    if (typeof mpegts === 'undefined') {
      showError('mpegts.js 没有加载');
      return;
    }

    setStageState('连接中…');
    connectedAt = Date.now();
    stallHits = [];
    player = mpegts.createPlayer({
      type: 'flv',
      isLive: true,
      url: '/stream?room=' + encodeURIComponent(room) +
           (currentQn > 0 ? '&qn=' + currentQn : '') + '&t=' + Date.now(),
      enableStashBuffer: false,
      liveBufferLatencyChasing: true
    });

    player.attachMediaElement(video);
    player.load();
    player.on(mpegts.Events.ERROR, function () {
      destroyPlayer();
      showError('直播连接中断，正在重试…');
      if (!stopped) {
        retryTimer = setTimeout(connect, 6000);
      }
    });

    try {
      var p = player.play();
      if (p && typeof p.catch === 'function') p.catch(function () { });
    } catch (e) { }
  }

  video.addEventListener('playing', function () {
    hideError();
    setStageState('直播中');
    playButton.textContent = '❚❚';
    stallHits = [];
    fetch('/api/info').then(function (r) { return r.json(); }).then(function (d) {
      if (d && d.qualities && d.qualities.length) setQualities(d.qualities, d.qn);
    }).catch(function () { });
  });
  video.addEventListener('pause', function () { playButton.textContent = '▶'; });
  video.addEventListener('waiting', function () {
    setStageState('缓冲中…');
    maybeDowngrade();
  });
  video.addEventListener('stalled', maybeDowngrade);
  video.addEventListener('error', function () {
    showError('视频播放失败，正在重试…');
    if (!stopped && !retryTimer) retryTimer = setTimeout(connect, 6000);
  });

  playButton.addEventListener('click', function () {
    if (video.paused) {
      var p = video.play();
      if (p && typeof p.catch === 'function') p.catch(function () { });
    } else {
      video.pause();
    }
  });

  muteButton.addEventListener('click', function () {
    video.muted = !video.muted;
    savePlaybackSettings();
    muteButton.textContent = video.muted ? '🔇' : '🔊';
  });

  volume.addEventListener('input', function () {
    video.volume = Number(volume.value);
    video.muted = video.volume === 0;
    savePlaybackSettings();
    muteButton.textContent = video.muted ? '🔇' : '🔊';
  });

  document.getElementById('retry').addEventListener('click', connect);

  function renderEmojiPack(index) {
    activeEmojiPack = index;
    var packs = emojiPacks || [];
    emojiTabs.innerHTML = '';
    packs.forEach(function (p, i) {
      var tab = document.createElement('button');
      tab.type = 'button';
      tab.textContent = p.name || '表情';
      tab.className = i === index ? 'on' : '';
      tab.addEventListener('click', function () { renderEmojiPack(i); });
      emojiTabs.appendChild(tab);
    });
    emojiGrid.innerHTML = '';
    var pack = packs[index];
    if (!pack || !pack.items) return;
    pack.items.forEach(function (item) {
      var btn = document.createElement('button');
      btn.type = 'button';
      btn.title = (item.name || '表情') + (item.perm === 1 ? '' : '（不可发送）');
      var img = document.createElement('img');
      img.src = item.url;
      img.alt = item.name || '表情';
      btn.appendChild(img);
      btn.addEventListener('click', function () {
        fetch('/api/send', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ emoticon: { unique: item.unique } })
        }).then(function (r) { return r.json(); }).then(function (d) {
          if (d && d.ok) {
            setSendState('已发送表情', false, true);
            emojiPanel.hidden = true;
          } else {
            setSendState((d && d.message) || '表情发送失败', true);
          }
        }).catch(function () { setSendState('表情发送失败', true); });
      });
      emojiGrid.appendChild(btn);
    });
  }

  function loadEmoticons() {
    emojiTabs.innerHTML = '<span class="muted">正在读取表情…</span>';
    fetch('/api/emoticons?room=' + encodeURIComponent(room) + '&t=' + Date.now())
      .then(function (r) { return r.json(); })
      .then(function (d) {
        emojiPacks = (d && d.packs) || [];
        if (!emojiPacks.length) {
          emojiGrid.innerHTML = '';
          emojiTabs.innerHTML = '没有可用表情';
          return;
        }
        renderEmojiPack(0);
      })
      .catch(function () {
        emojiTabs.innerHTML = '读取表情失败';
      });
  }

  emojiBtn.addEventListener('click', function () {
    var willShow = emojiPanel.hidden;
    emojiPanel.hidden = !willShow;
    wheelPanel.hidden = true;
    if (willShow) loadEmoticons();
  });

  function setWheelStatus(text) {
    wheelStatus.textContent = text || '';
  }

  function refreshWheelStatus() {
    fetch('/api/wheel/status?t=' + Date.now()).then(function (r) { return r.json(); }).then(function (d) {
      if (!d) return;
      if (d.running) setWheelStatus('运行中 · ' + d.sent + '/' + d.total);
      else if (d.reason) setWheelStatus(d.reason);
    }).catch(function () { });
  }

  wheelToggle.addEventListener('click', function () {
    var willShow = wheelPanel.hidden;
    wheelPanel.hidden = !willShow;
    emojiPanel.hidden = true;
    if (willShow) {
      refreshWheelStatus();
      if (!wheelPoll) wheelPoll = setInterval(refreshWheelStatus, 2000);
    } else if (wheelPoll) {
      clearInterval(wheelPoll);
      wheelPoll = null;
    }
  });

  document.getElementById('wheel-start').addEventListener('click', function () {
    var text = (document.getElementById('wheel-text').value || '').trim();
    var interval = Number(document.getElementById('wheel-interval').value) || 3;
    var count = Number(document.getElementById('wheel-count').value) || 20;
    if (!text) { setWheelStatus('先输入内容'); return; }
    fetch('/api/wheel/start', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ text: text, interval: interval, count: count })
    }).then(function (r) { return r.json(); }).then(function (d) {
      if (d && d.ok) setWheelStatus('已开始 · 0/' + d.count);
      else setWheelStatus((d && d.message) || '启动失败');
    }).catch(function () { setWheelStatus('请求失败'); });
  });

  document.getElementById('wheel-stop').addEventListener('click', function () {
    fetch('/api/wheel/stop', { method: 'POST' }).then(function (r) { return r.json(); }).then(function () {
      setWheelStatus('已停止');
    }).catch(function () { });
  });

  function send() {
    var text = (input.value || '').trim();
    if (!text) return;
    if (text.length > 30) {
      setSendState('弹幕最长 30 个字', true);
      return;
    }
    input.value = '';
    sendQueue.push(text);
    setSendState('已加入发送队列', false);
    processQueue();
  }

  function delay(ms) {
    return new Promise(function (resolve) { setTimeout(resolve, ms); });
  }

  function postOne(text, attempt) {
    return fetch('/api/send', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ text: text })
    }).then(function (r) { return r.json(); }).then(function (d) {
      if (d && d.ok) return { ok: true };

      var message = (d && d.message) || '发送失败';
      var retryable = d && (d.code === 429 || /太快|稍等|频繁|限流/.test(message));
      if (retryable && attempt < 2) {
        setSendState('发送受限，2 秒后重试…', false);
        return delay(2600).then(function () { return postOne(text, attempt + 1); });
      }
      return { ok: false, message: message };
    }).catch(function () {
      if (attempt < 2) {
        setSendState('网络失败，2 秒后重试…', false);
        return delay(2000).then(function () { return postOne(text, attempt + 1); });
      }
      return { ok: false, message: '发送失败，请检查本机服务' };
    });
  }

  function processQueue() {
    if (sending || !sendQueue.length) {
      if (!sendQueue.length) sendButton.disabled = false;
      return;
    }

    sending = true;
    sendButton.disabled = true;
    var text = sendQueue[0];
    var wait = Math.max(0, sendReadyAt - Date.now());
    setTimeout(function () {
      sendReadyAt = Date.now() + 2500;
      processNext(text);
    }, wait);
  }

  function processNext(text) {
    postOne(text, 0).then(function (result) {
      sendQueue.shift();
      if (result.ok) {
        lastDmText = text;
        lastDmAt = Date.now();
        addChat('我', text, false);
        flyDanmaku(text);
        setSendState('已发送 ✓', false, true);
      } else {
        setSendState(result.message || '发送失败', true);
      }
      sending = false;
      if (sendQueue.length) setTimeout(processQueue, 300);
      else sendButton.disabled = false;
    });
  }

  function setSendState(text, error, ok) {
    sendState.textContent = text || '';
    sendState.className = error ? 'err' : (ok ? 'ok' : '');
  }

  sendButton.addEventListener('click', send);
  input.addEventListener('keydown', function (e) {
    if (e.key === 'Enter') send();
  });

  quality.addEventListener('change', function () {
    var qn = Number(quality.value) || 0;
    autoMode = qn === 0;
    currentQn = qn;
    connect();
  });

  function maybeDowngrade() {
    if (!autoMode || !quality.options.length) return;
    var now = Date.now();
    if (now - connectedAt < 12000 || now - lastDowngradeAt < 30000) return;

    stallHits = stallHits.filter(function (t) { return now - t < 30000; });
    stallHits.push(now);
    if (stallHits.length < 2) return;

    var idx = quality.selectedIndex;
    if (idx < 0 || idx >= quality.options.length - 1) return;
    var next = quality.options[idx + 1];
    if (!next || next.value === '0') return;

    currentQn = Number(next.value) || 0;
    lastDowngradeAt = now;
    stallHits = [];
    quality.value = next.value;
    setStageState('网络卡顿，已自动降到 ' + next.textContent);
    connect();
  }

  document.getElementById('toggle-fly').addEventListener('click', function () {
    flyEnabled = !flyEnabled;
    this.classList.toggle('on', flyEnabled);
    if (!flyEnabled) danmakuLayer.innerHTML = '';
  });

  document.getElementById('toggle-scroll').addEventListener('click', function () {
    autoScroll = !autoScroll;
    this.classList.toggle('on', autoScroll);
    if (autoScroll) chatList.scrollTop = chatList.scrollHeight;
  });

  document.getElementById('clear-chat').addEventListener('click', function () {
    chatList.innerHTML = '';
    lineCount = 0;
    danmakuLayer.innerHTML = '';
  });

  function setQualities(list, qn) {
    quality.innerHTML = '';
    var auto = document.createElement('option');
    auto.value = '0';
    auto.textContent = '自动';
    quality.appendChild(auto);

    (list || []).forEach(function (q) {
      var opt = document.createElement('option');
      opt.value = String(q.qn);
      opt.textContent = q.desc || ('qn ' + q.qn);
      quality.appendChild(opt);
    });

    if (qn > 0 && (list || []).some(function (q) { return q.qn === qn; })) {
      currentQn = qn;
      quality.value = String(qn);
    } else if (!qn) {
      currentQn = 0;
      quality.value = '0';
    } else if (quality.options.length > 1) {
      currentQn = Number(quality.options[1].value) || 0;
      quality.value = quality.options[1].value;
    }
  }

  function bindDmSettings() {
    var panel = document.getElementById('dm-panel');
    var size = document.getElementById('dm-size');
    var opacity = document.getElementById('dm-opacity');
    var speed = document.getElementById('dm-speed');
    var area = document.getElementById('dm-area');
    var color = document.getElementById('dm-color');
    var stroke = document.getElementById('dm-stroke');
    var noOverlap = document.getElementById('dm-no-overlap');
    var special = document.getElementById('dm-special');
    var scSide = document.getElementById('dm-sc-side');
    var scOpacity = document.getElementById('dm-sc-opacity');

    size.value = String(dm.size);
    opacity.value = String(dm.opacity);
    speed.value = String(dm.speed);
    area.value = dm.area;
    color.value = dm.color;
    stroke.value = String(dm.stroke);
    noOverlap.checked = dm.noOverlap;
    special.checked = dm.special;

    document.getElementById('dm-settings').addEventListener('click', function () {
      panel.hidden = !panel.hidden;
      this.classList.toggle('on', !panel.hidden);
    });

    function changed() {
      dm.size = Number(size.value) || 22;
      dm.opacity = Number(opacity.value) || 100;
      dm.speed = Number(speed.value) || 9;
      dm.area = area.value || 'full';
      dm.color = color.value || '#ffffff';
      dm.stroke = Number(stroke.value) === 0 ? 0 : 1;
      dm.noOverlap = noOverlap.checked;
      dm.special = special.checked;
      dm.scSide = scSide.value === 'right' ? 'right' : 'left';
      dm.scOpacity = Number(scOpacity.value) || 85;
      applyDmSettings();
    }

    size.addEventListener('input', changed);
    opacity.addEventListener('input', changed);
    speed.addEventListener('input', changed);
    area.addEventListener('change', changed);
    color.addEventListener('change', changed);
    stroke.addEventListener('change', changed);
    noOverlap.addEventListener('change', changed);
    special.addEventListener('change', changed);
    scSide.addEventListener('change', changed);
    scOpacity.addEventListener('input', changed);

    document.querySelectorAll('#dm-panel [data-preset]').forEach(function (button) {
      button.addEventListener('click', function () {
        var preset = button.getAttribute('data-preset');
        if (preset === 'nofly') {
          flyEnabled = false;
          document.getElementById('toggle-fly').classList.remove('on');
          setSendState('飞屏已关闭', false);
          return;
        }

        flyEnabled = true;
        document.getElementById('toggle-fly').classList.add('on');
        if (preset === 'simple') {
          dm.size = 20; dm.opacity = 80; dm.speed = 11; dm.area = 'top';
          dm.color = '#ffffff'; dm.stroke = 0;
        } else if (preset === 'bright') {
          dm.size = 26; dm.opacity = 100; dm.speed = 8; dm.area = 'full';
          dm.color = '#ffe066'; dm.stroke = 1;
        }

        size.value = String(dm.size);
        opacity.value = String(dm.opacity);
        speed.value = String(dm.speed);
        area.value = dm.area;
        color.value = dm.color;
        stroke.value = String(dm.stroke);
        noOverlap.checked = dm.noOverlap;
        special.checked = dm.special;
        scSide.value = dm.scSide;
        scOpacity.value = String(dm.scOpacity);
        applyDmSettings();
        setSendState('已应用弹幕预设', false, true);
      });
    });
  }
  bindDmSettings();

  // C# 桥：弹幕 / 状态 / 房间信息
  if (window.chrome && window.chrome.webview) {
    window.chrome.webview.addEventListener('message', function (e) {
      var m = e.data || {};
      if (m.type === 'danmaku') {
        if (m.text === lastDmText && Date.now() - lastDmAt < 1200) return;
        lastDmText = m.text || '';
        lastDmAt = Date.now();
        addChat(m.uname, m.text, false);
        if (m.special) {
          scTotal += Number(m.price) || 0;
          updateChatStats();
          showSpecialDanmaku(m.uname, m.text, Number(m.price) || 0, Number(m.keepTime) || 0);
        } else flyDanmaku(m.text);
        chatState.textContent = '实时';
      } else if (m.type === 'state') {
        chatState.textContent = m.text || '';
        if (m.text) addChat('', m.text, true);
      } else if (m.type === 'info') {
        if (m.title) roomTitle.textContent = m.title;
        if (typeof m.logged === 'boolean') {
          loginState.textContent = m.logged ? '已登录' : '未登录';
        }
      }
    });
  }

  fetch('/api/info').then(function (r) { return r.json(); }).then(function (d) {
    if (!d) return;
    if (d.title) roomTitle.textContent = d.title;
    if (d.room) room = String(d.room);
    loginState.textContent = d.logged ? '已登录' : '未登录';
    setQualities(d.qualities, d.qn);
  }).catch(function () { });

  pureExit.addEventListener('click', function () { document.body.classList.remove('pure'); });
  document.addEventListener('keydown', function (e) {
    var tag = (e.target && e.target.tagName) || '';
    if (tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT') return;
    if (e.key === 'Escape') {
      document.body.classList.remove('pure');
      return;
    }
    if (e.code === 'Space') {
      e.preventDefault();
      if (video.paused) {
        var p = video.play();
        if (p && typeof p.catch === 'function') p.catch(function () { });
      } else {
        video.pause();
      }
    } else if (e.key === 'f' || e.key === 'F') {
      if (document.fullscreenElement) document.exitFullscreen();
      else document.documentElement.requestFullscreen().catch(function () { });
    } else if (e.key === 'm' || e.key === 'M') {
      video.muted = !video.muted;
      savePlaybackSettings();
      muteButton.textContent = video.muted ? '🔇' : '🔊';
    }
  });

  function formatClipTime(sec) {
    sec = Math.max(0, Math.floor(Number(sec) || 0));
    var h = Math.floor(sec / 3600);
    var m = Math.floor((sec % 3600) / 60);
    var s = sec % 60;
    return (h > 0 ? h + ':' : '') +
      String(m).padStart(2, '0') + ':' + String(s).padStart(2, '0');
  }

  const byId = id => document.getElementById(id);
  const editor = byId('editor'), film = byId('film'), cover = byId('cover');
  let generation = 0, exporting = false, preview = null, coverData = '';

  function takeCover() {
    if (video.readyState < 2) return;
    cover.getContext('2d').drawImage(video, 0, 0, cover.width, cover.height);
    coverData = cover.toDataURL('image/jpeg', .88);
  }
  byId('take-cover').onclick = takeCover;
  function stopPreview() {
    if (preview) preview.destroy();
    preview = null;
  }
  function thumbnails(duration) {
    if (typeof Hls === 'undefined') return;
    const source = document.createElement('video');
    source.muted = true;
    const hls = preview = new Hls({maxBufferLength:4, maxMaxBufferLength:8, backBufferLength:2, startPosition:0});
    let n = 0;
    function seek() {
      if (preview !== hls) return;
      if (n >= 10) { stopPreview(); return; }
      source.currentTime = duration * (n + .5) / 10;
    }
    source.onloadedmetadata = seek;
    source.onseeked = () => {
      if (preview !== hls || source.readyState < 2) return;
      const canvas = document.createElement('canvas');
      canvas.width = 160; canvas.height = 90;
      canvas.getContext('2d').drawImage(source,0,0,160,90);
      film.appendChild(canvas);
      n++;
      seek();
    };
    hls.attachMedia(source);
    hls.loadSource('/dvr/' + encodeURIComponent(room) + '/index.m3u8');
    setTimeout(() => { if (preview === hls) stopPreview(); }, 30000);
  }

  function clipRefreshRange() {
    if (!clipDuration) return;
    const a = +clipStart.value, b = +clipEnd.value;
    clipRange.textContent = formatClipTime(a) + ' – ' + formatClipTime(b) + '  ·  ' + formatClipTime(b-a);
    byId('selection').style.left = 100*a/clipDuration + '%';
    byId('selection').style.width = 100*(b-a)/clipDuration + '%';
  }
  function recent(seconds) {
    if (!clipDuration) return;
    clipStart.value = Math.max(0,clipDuration-seconds);
    clipEnd.value = clipDuration;
    clipRefreshRange();
    video.currentTime = +clipStart.value;
    byId('viewport').scrollLeft = byId('strip').offsetWidth;
  }
  document.querySelectorAll('.presets button').forEach(btn => btn.onclick = () => recent(parseInt(btn.textContent)));
  byId('zoom').oninput = e => {
    const strip = byId('strip'), viewport = byId('viewport');
    strip.style.width = 100*e.target.value + '%';
    viewport.scrollLeft = strip.offsetWidth * (+clipStart.value + +clipEnd.value) / (2 * (clipDuration || 1)) - viewport.clientWidth/2;
  };

  async function loadClip(id) {
    try {
      const response = await fetch('/api/dvr/status?room=' + encodeURIComponent(room) + '&t=' + Date.now());
      const d = await response.json();
      if (generation !== id) return;
      if (d.ok && String(d.room) === room && d.ready && d.duration >= 1) {
        dvrReady = true;
        clipDuration = dvrDuration = Math.floor(d.duration);
        [clipStart,clipEnd,clipPlayhead].forEach(input => input.max = clipDuration);
        byId('ticks').replaceChildren();
        for (let i=0;i<=5;i++) {
          const tick = document.createElement('span');
          tick.textContent = formatClipTime(clipDuration*i/5);
          byId('ticks').appendChild(tick);
        }
        clipStart.value = Math.max(0,clipDuration-300);
        clipEnd.value = clipDuration;
        clipRefreshRange();
        clipExport.disabled = exporting;
        setClipStatus('已载入本地缓存 · ' + formatClipTime(clipDuration));
        dvrMode = true;
        connect();
        thumbnails(clipDuration);
        return;
      }
      setClipStatus(d.message || '等待本地直播缓存…');
    } catch (e) {
      if (generation !== id) return;
      setClipStatus('暂时无法读取缓存，正在重试');
    }
    clipPollTimer = setTimeout(() => loadClip(id),3000);
  }
  function toggleClipTimeline() {
    generation++;
    clearTimeout(clipPollTimer);
    const open = clipTimeline.hidden;
    document.body.classList.toggle('editing',open);
    editor.hidden = clipTimeline.hidden = !open;
    film.replaceChildren();
    stopPreview();
    if (!open) {
      if (dvrMode) {
        dvrMode = dvrReady = false;
        connect();
      }
      return;
    }
    clipDuration = 0;
    clipExport.disabled = true;
    clipRange.textContent = '正在读取…';
    byId('zoom').value = 1;
    byId('strip').style.width = '100%';
    coverData = '';
    cover.getContext('2d').clearRect(0,0,cover.width,cover.height);
    try { takeCover(); } catch (e) { setClipStatus('请在回看时选取封面'); }
    loadClip(generation);
  }
  clipClose.onclick = byId('cancel').onclick = toggleClipTimeline;
  clipPlayhead.oninput = () => { if (dvrMode) video.currentTime = +clipPlayhead.value; };
  video.addEventListener('timeupdate', () => {
    if (!dvrMode || !clipDuration) return;
    if (video.currentTime >= +clipEnd.value && !video.paused) video.pause();
    clipPlayhead.value = video.currentTime;
  });
  clipStart.oninput = () => {
    clipStart.value = Math.min(+clipStart.value, +clipEnd.value-1);
    clipRefreshRange();
  };
  clipEnd.oninput = () => {
    clipEnd.value = Math.max(+clipEnd.value, +clipStart.value+1);
    clipRefreshRange();
  };
  clipStart.onchange = () => { if (dvrMode) video.currentTime = +clipStart.value; };
  clipEnd.onchange = () => { if (dvrMode) video.currentTime = +clipEnd.value-.25; };
  function setClipStatus(text) { clipStatus.textContent = text; }
  function renderClipList() {
    clipList.innerHTML = '';
    clipItems.forEach(function (it, index) {
      var row = document.createElement('div');
      row.className = 'clip-item';
      row.textContent = '#' + (index + 1) + '  ' + formatClipTime(it.start) + ' - ' + formatClipTime(it.end);
      var remove = document.createElement('button');
      remove.type = 'button';
      remove.textContent = '×';
      remove.addEventListener('click', function () {
        clipItems.splice(index, 1);
        renderClipList();
      });
      row.appendChild(remove);
      clipList.appendChild(row);
    });
  }

  function exportRange(start, end) {
    return fetch('/api/clip', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ start: start, end: end, source: 'dvr', title: byId('clip-title').value, cover: coverData, room: room })
    }).then(function (r) { return r.json(); });
  }

  clipAdd.addEventListener('click', function () {
    if (clipDuration <= 0) return;
    var start = Math.max(0, Math.min(clipDuration, Number(clipStart.value) || 0));
    var end = Math.max(start + 1, Math.min(clipDuration, Number(clipEnd.value) || 0));
    clipItems.push({ start: start, end: end });
    renderClipList();
    setClipStatus('已加入列表 · ' + clipItems.length + ' 段');
  });

  clipExport.addEventListener('click', async function () {
    if (clipDuration <= 0) return;
    var items = clipItems.length ? clipItems.slice() : [{
      start: Math.max(0, Math.min(clipDuration, Number(clipStart.value) || 0)),
      end: Math.max(1, Math.min(clipDuration, Number(clipEnd.value) || 0))
    }];
    clipExport.disabled = true;
    exporting = true;
    clipAdd.disabled = true;
    clipList.inert = true;
    const results = [], failed = [];
    var done = 0;
    for (var i = 0; i < items.length; i++) {
      setClipStatus('正在导出 ' + (i + 1) + '/' + items.length + '…');
      try {
        var d = await exportRange(items[i].start, items[i].end);
        if (d && d.ok) {
          done++;
          results.push(d.path + (d.savedCover ? '（含 JPG 封面）' : ''));
        } else { failed.push(items[i]); results.push(d.message || '导出失败'); }
      } catch (e) {
        failed.push(items[i]); results.push('导出请求失败');
      }
    }
    exporting = false; clipList.inert = false; clipAdd.disabled = false;
    clipExport.disabled = !clipDuration;
    if (clipItems.length) {
      clipItems = failed;
      renderClipList();
    }
    setClipStatus('已导出 ' + done + '/' + items.length + ' 段 · ' + results.join(' · '));
  });

  document.getElementById('back').addEventListener('click', function () {
    if (window.chrome && window.chrome.webview) {
      window.chrome.webview.postMessage({ type: 'back' });
    }
  });

  const moreMenu = document.getElementById('more-actions');
  document.addEventListener('pointerdown', e => { if (!moreMenu.contains(e.target)) moreMenu.open = false; });
  document.addEventListener('keydown', e => { if (e.key === 'Escape') moreMenu.open = false; });
  document.querySelectorAll('#stage [data-action]').forEach(function (button) {
    button.addEventListener('click', function (e) {
      e.stopPropagation();
      var action = button.getAttribute('data-action');
      moreMenu.open = false;
      if (action === 'clip') {
        toggleClipTimeline();
        return;
      }
      if (action === 'pure') {
        document.body.classList.toggle('pure');
        return;
      }
      if (window.chrome && window.chrome.webview) {
        window.chrome.webview.postMessage({
          type: 'command',
          action: action
        });
      }
    });
  });

  connect();
})();
