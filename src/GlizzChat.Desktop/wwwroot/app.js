(() => {
  "use strict";
  const $ = (id) => document.getElementById(id);
  const apiDefault = "http://127.0.0.1:5080";
  const remember = window.glizzRememberSession === true;
  const localStore = remember ? window.localStorage : window.sessionStorage;
  const tokenKey = "glizz.auth.token";
  let serverUrl = (localStore.getItem("glizz.server.url") || apiDefault).replace(/\/$/, "");
  let token = localStore.getItem(tokenKey) || "";
  let me = null, hub = null, authMode = "login";
  let activeServer = null, activeTargetType = null, activeTargetId = null, activeTargetName = "";
  let activeVoiceChannel = null, localStream = null, voicePeers = new Map();
  let callPeer = null, callTargetId = null, pendingCall = null, pendingDirectIce = [];
  let typingTimer = null, typingStopTimer = null, toastTimer = null;
  let presence = new Map(), conversations = [], servers = [];

  const api = async (path, options = {}) => {
    const headers = new Headers(options.headers || {});
    if (token) headers.set("Authorization", "Bearer " + token);
    if (options.body && !(options.body instanceof FormData)) headers.set("Content-Type", "application/json");
    const response = await fetch(serverUrl + path, { ...options, headers });
    const raw = await response.text();
    let data = null;
    try { data = raw ? JSON.parse(raw) : null; } catch { data = raw; }
    if (!response.ok) throw new Error(data && data.error ? data.error :
      response.status === 401 ? "Please sign in again." :
      response.status === 403 ? "You don't have permission to do that." : "Request failed (" + response.status + ").");
    return data;
  };

  function toast(message) {
    const el = $("toast");
    el.textContent = message;
    el.classList.add("show");
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => el.classList.remove("show"), 2700);
  }
  function setConnection(status, label) {
    const pill = $("connectionPill");
    pill.className = "connection-pill " + status;
    pill.innerHTML = "<i></i> " + label;
  }
  function initials(value) {
    return (value || "?").trim().split(/\s+/).slice(0, 2).map(x => x[0]).join("").toUpperCase() || "?";
  }
  function setToken(value) {
    token = value || "";
    if (token) localStore.setItem(tokenKey, token);
    else localStore.removeItem(tokenKey);
  }
  function setAuthError(message) { $("authError").textContent = message || ""; }
  function updateAuthMode(mode) {
    authMode = mode;
    document.querySelectorAll("[data-auth-mode]").forEach(button => button.classList.toggle("active", button.dataset.authMode === mode));
    const registering = mode === "register";
    $("username").classList.toggle("hidden", !registering);
    $("usernameLabel").classList.toggle("hidden", !registering);
    $("username").required = registering;
    $("email").classList.toggle("hidden", !registering);
    $("emailLabel").classList.toggle("hidden", !registering);
    $("email").required = registering;
    $("loginName").classList.toggle("hidden", registering);
    $("loginNameLabel").classList.toggle("hidden", registering);
    $("loginName").required = !registering;
    $("authSubmitText").textContent = registering ? "Create your account" : "Continue";
    $("password").autocomplete = registering ? "new-password" : "current-password";
    setAuthError("");
  }
  function showApp() { $("authGate").classList.add("hidden"); $("appShell").classList.remove("hidden"); }
  function showAuth() { $("appShell").classList.add("hidden"); $("authGate").classList.remove("hidden"); }

  async function submitAuth(event) {
    event.preventDefault();
    setAuthError("");
    const registering = authMode === "register";
    const body = registering
      ? { username: $("username").value.trim(), email: $("email").value.trim(), password: $("password").value }
      : { usernameOrEmail: $("loginName").value.trim(), password: $("password").value };
    try {
      const result = await api(registering ? "/api/auth/register" : "/api/auth/login", {
        method: "POST", body: JSON.stringify(body)
      });
      setToken(result.token);
      me = result.user;
      await bootWorkspace();
    } catch (error) { setAuthError(error.message); }
  }

  async function restoreSession() {
    if (!token) return;
    try { me = await api("/api/auth/me"); await bootWorkspace(); }
    catch { setToken(""); }
  }

  async function bootWorkspace() {
    showApp();
    $("myUsername").textContent = me.username;
    $("myAvatar").textContent = initials(me.username);
    $("homeButton").classList.add("active");
    try {
      const [serverItems, conversationItems] = await Promise.all([api("/api/servers"), api("/api/conversations")]);
      servers = serverItems || [];
      conversations = conversationItems || [];
      renderServers();
      renderConversations();
      await connectHub();
      if (servers.length) await selectServer(servers[0]);
      else showWelcome();
      refreshMembers();
    } catch (error) { toast(error.message); }
  }

  async function connectHub() {
    if (!window.signalR) {
      setConnection("offline", "Realtime unavailable");
      toast("Could not load the realtime client. Check your internet connection.");
      return;
    }
    if (hub) { try { await hub.stop(); } catch { } }
    hub = new signalR.HubConnectionBuilder()
      .withUrl(serverUrl + "/hub", { accessTokenFactory: () => token })
      .withAutomaticReconnect()
      .configureLogging(signalR.LogLevel.Warning)
      .build();

    hub.on("ReceiveMessage", message => {
      if (message.targetType === activeTargetType && message.targetId === activeTargetId) appendMessage(message);
    });
    hub.on("TypingChanged", event => {
      $("typingLine").textContent = event.userId !== me.id && event.isTyping ? event.username + " is typing…" : "";
    });
    hub.on("PresenceChanged", event => { presence.set(event.userId, event.status); refreshMembers(); });
    hub.on("VoicePeerJoined", event => createVoicePeer(event.userId, event.username, activeVoiceChannel, true));
    hub.on("VoicePeerLeft", event => removeVoicePeer(event.userId));
    hub.on("VoiceSignal", payload => handleVoiceSignal(payload));
    hub.on("CallSignal", payload => handleCallSignal(payload));
    hub.onreconnecting(() => setConnection("offline", "Reconnecting"));
    hub.onreconnected(async () => {
      setConnection("connected", "Connected");
      if (activeTargetId) await hub.invoke("JoinTarget", activeTargetType, activeTargetId).catch(() => {});
      if (activeVoiceChannel) await hub.invoke("JoinVoiceChannel", activeVoiceChannel).catch(() => {});
    });
    hub.onclose(() => setConnection("offline", "Disconnected"));
    try {
      await hub.start();
      setConnection("connected", "Connected");
      await hub.invoke("SetPresence", "online");
    } catch (error) { setConnection("offline", "Offline"); toast("Realtime connection failed: " + error.message); }
  }

  function renderServers() {
    const rail = $("serverRail");
    rail.innerHTML = "";
    servers.forEach(server => {
      const button = document.createElement("button");
      button.className = "server-icon" + (activeServer && activeServer.id === server.id ? " active" : "");
      button.textContent = initials(server.name).slice(0, 2);
      button.title = server.name;
      button.addEventListener("click", () => selectServer(server));
      rail.appendChild(button);
    });
  }

  async function selectServer(server) {
    activeServer = server;
    activeTargetType = null; activeTargetId = null; activeTargetName = "";
    $("homeButton").classList.remove("active");
    $("workspaceTitle").textContent = server.name;
    $("chatTitle").textContent = server.name;
    $("chatSubtitle").textContent = "Community channels";
    $("chatSymbol").textContent = "✳";
    renderServers();
    renderChannelList(await api("/api/servers/" + encodeURIComponent(server.id) + "/channels"));
    showWelcome();
    refreshMembers();
  }

  function renderChannelList(channels) {
    const list = $("channelList");
    list.innerHTML = "";
    if (!channels.length) { list.innerHTML = '<div class="sidebar-hint">No channels yet. Create one to get started.</div>'; return; }
    channels.forEach(channel => {
      const button = document.createElement("button");
      button.className = "channel-item" + (channel.type === "voice" ? " voice" : "");
      button.dataset.id = channel.id;
      const glyph = document.createElement("span");
      glyph.className = "channel-glyph";
      glyph.textContent = channel.type === "voice" ? "◖" : "#";
      const label = document.createElement("span");
      label.textContent = channel.name;
      button.append(glyph, label);
      if (channel.type === "voice") {
        const meta = document.createElement("span");
        meta.className = "channel-meta"; meta.textContent = "VOICE"; button.appendChild(meta);
      }
      button.addEventListener("click", () => channel.type === "voice"
        ? joinVoiceChannel(channel)
        : selectTarget("channel", channel.id, channel.name));
      list.appendChild(button);
    });
  }

  async function selectTarget(type, id, name) {
    if (!hub || hub.state !== signalR.HubConnectionState.Connected) { toast("Connect to the server before opening a chat."); return; }
    activeTargetType = type; activeTargetId = id; activeTargetName = name;
    document.querySelectorAll(".channel-item,.conversation-item").forEach(item => item.classList.toggle("active", item.dataset.id === id));
    $("chatTitle").textContent = name;
    $("chatSubtitle").textContent = type === "channel" ? "Messages in this channel" : "A private space for your people";
    $("chatSymbol").textContent = type === "channel" ? "#" : "✧";
    $("welcomeState").classList.add("hidden");
    $("messageScroll").classList.remove("hidden");
    $("composer").classList.remove("hidden");
    $("messageList").innerHTML = "";
    $("typingLine").textContent = "";
    try {
      await hub.invoke("JoinTarget", type, id);
      const messages = await api("/api/messages/" + type + "/" + encodeURIComponent(id));
      messages.forEach(appendMessage);
      $("messageInput").focus();
    } catch (error) { toast(error.message); showWelcome(); }
  }

  function showWelcome() {
    $("welcomeState").classList.remove("hidden");
    $("messageScroll").classList.add("hidden");
    $("composer").classList.add("hidden");
    $("chatTitle").textContent = activeServer ? activeServer.name : "Welcome to Glizz";
    $("chatSubtitle").textContent = activeServer ? "Choose a channel to start talking" : "A little space for your people";
    $("chatSymbol").textContent = activeServer ? "✳" : "G";
    $("typingLine").textContent = "";
  }

  function appendMessage(message) {
    if (document.querySelector('[data-message-id="' + CSS.escape(message.id) + '"]')) return;
    const row = document.createElement("article");
    row.className = "message" + (message.authorId === me.id ? " own" : "");
    row.dataset.messageId = message.id;
    const avatar = document.createElement("div");
    avatar.className = "message-avatar"; avatar.textContent = initials(message.authorName);
    const body = document.createElement("div"); body.className = "message-body";
    const meta = document.createElement("div"); meta.className = "message-meta";
    const author = document.createElement("strong"); author.textContent = message.authorName;
    const time = document.createElement("time");
    time.textContent = new Date(message.createdAt).toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" });
    const text = document.createElement("div"); text.className = "message-text"; text.textContent = message.content;
    meta.append(author, time); body.append(meta, text); row.append(avatar, body);
    $("messageList").appendChild(row);
    $("messageScroll").scrollTop = $("messageScroll").scrollHeight;
  }

  async function sendMessage(event) {
    event.preventDefault();
    const input = $("messageInput"), content = input.value.trim();
    if (!content || !hub || !activeTargetId) return;
    try {
      await hub.invoke("SendMessage", activeTargetType, activeTargetId, content);
      input.value = ""; input.style.height = "auto";
      await hub.invoke("SendTyping", activeTargetType, activeTargetId, false).catch(() => {});
    } catch (error) { toast(error.message); }
  }

  function onTyping() {
    if (!hub || !activeTargetId) return;
    clearTimeout(typingTimer); clearTimeout(typingStopTimer);
    typingTimer = setTimeout(() => hub.invoke("SendTyping", activeTargetType, activeTargetId, true).catch(() => {}), 180);
    typingStopTimer = setTimeout(() => hub.invoke("SendTyping", activeTargetType, activeTargetId, false).catch(() => {}), 1100);
  }

  async function refreshConversations() {
    conversations = await api("/api/conversations");
    renderConversations();
  }
  function renderConversations() {
    const list = $("conversationList"); list.innerHTML = "";
    conversations.forEach(conversation => {
      const button = document.createElement("button"); button.className = "conversation-item"; button.dataset.id = conversation.id;
      const avatar = document.createElement("span"); avatar.className = "avatar"; avatar.textContent = initials(conversation.name);
      const name = document.createElement("span"); name.textContent = conversation.name;
      button.append(avatar, name);
      button.addEventListener("click", () => selectTarget("conversation", conversation.id, conversation.name));
      list.appendChild(button);
    });
    if (!conversations.length) list.innerHTML = '<div class="sidebar-hint">Your DMs will show up here.</div>';
  }

  function openModal({ eyebrow = "MAKE IT YOURS", title, description = "", fields, submit = "Continue", onSubmit }) {
    $("modalEyebrow").textContent = eyebrow; $("modalTitle").textContent = title;
    $("modalDescription").textContent = description; $("modalFields").innerHTML = fields;
    $("modalSubmit").textContent = submit; $("modalError").textContent = "";
    $("modalLayer").classList.remove("hidden");
    $("modalForm").onsubmit = async event => {
      event.preventDefault(); $("modalError").textContent = "";
      const values = Object.fromEntries(new FormData($("modalForm")).entries());
      try { await onSubmit(values); $("modalLayer").classList.add("hidden"); }
      catch (error) { $("modalError").textContent = error.message; }
    };
  }

  function createServer() {
    openModal({
      title: "Create a server", description: "Start a little community for your favorite people.",
      fields: '<div class="modal-field"><label>SERVER NAME</label><input name="name" maxlength="48" placeholder="The cozy corner" required></div>',
      submit: "Create server",
      onSubmit: async values => {
        const result = await api("/api/servers", { method: "POST", body: JSON.stringify({ name: values.name }) });
        servers = await api("/api/servers"); renderServers();
        const server = servers.find(x => x.id === result.id);
        if (server) await selectServer(server);
        toast("Your server is ready. Invite code: " + (result.inviteCode || result.id));
      }
    });
  }

  function showInviteCode() {
    if (!activeServer) { toast("Choose a server first."); return; }
    const code = activeServer.inviteCode || activeServer.id.slice(0, 12).toUpperCase();
    openModal({
      eyebrow: "BRING YOUR PEOPLE", title: "Invite to " + activeServer.name,
      description: "Share this invite code with people you want to join your community.",
      fields: '<div class="modal-field"><label>SERVER INVITE CODE</label><input name="inviteCode" value="' + escapeAttr(code) + '" readonly></div>',
      submit: "Copy invite code",
      onSubmit: async values => {
        await navigator.clipboard.writeText(values.inviteCode);
        toast("Invite code copied.");
      }
    });
  }

  function createChannel() {
    if (!activeServer) { toast("Choose a server first."); return; }
    openModal({
      eyebrow: "MAKE A SPACE", title: "Create a channel",
      description: "Give your community a place to talk or hang out.",
      fields: '<div class="modal-field"><label>CHANNEL NAME</label><input name="name" maxlength="48" placeholder="general-chat" required></div><div class="modal-field"><label>CHANNEL TYPE</label><select name="type"><option value="text">Text channel</option><option value="voice">Voice channel</option></select></div>',
      submit: "Create channel",
      onSubmit: async values => {
        await api("/api/servers/" + activeServer.id + "/channels", { method: "POST", body: JSON.stringify(values) });
        renderChannelList(await api("/api/servers/" + activeServer.id + "/channels"));
        toast("Channel created.");
      }
    });
  }

  function createGroup() {
    openModal({
      eyebrow: "GET YOUR PEOPLE TOGETHER", title: "New group chat",
      description: "Add registered Glizz usernames, separated by commas.",
      fields: '<div class="modal-field"><label>GROUP NAME</label><input name="name" maxlength="48" placeholder="Friday night crew" required></div><div class="modal-field"><label>MEMBER USERNAMES</label><input name="usernames" placeholder="alex, sam, jordan" required></div>',
      submit: "Create group",
      onSubmit: async values => {
        const usernames = values.usernames.split(",").map(x => x.trim()).filter(Boolean);
        const result = await api("/api/conversations", { method: "POST", body: JSON.stringify({ name: values.name, usernames }) });
        await refreshConversations();
        const conversation = conversations.find(x => x.id === result.id);
        if (conversation) await selectTarget("conversation", conversation.id, conversation.name);
        toast("Group chat created.");
      }
    });
  }

  function joinServer() {
    openModal({
      eyebrow: "FIND YOUR COMMUNITY", title: "Join a server",
      description: "Paste the invite code shared by a server member.",
      fields: '<div class="modal-field"><label>INVITE CODE</label><input name="inviteCode" placeholder="Paste invite code" required></div>',
      submit: "Join server",
      onSubmit: async values => {
        const result = await api("/api/servers/join", { method: "POST", body: JSON.stringify({ inviteCode: values.inviteCode.trim() }) });
        servers = await api("/api/servers"); renderServers();
        const server = servers.find(x => x.id === result.id);
        if (server) await selectServer(server);
        toast("Welcome to the server.");
      }
    });
  }

  async function showRoles() {
    if (!activeServer) { toast("Open a server first."); return; }
    const [roles, members] = await Promise.all([
      api("/api/servers/" + activeServer.id + "/roles"),
      api("/api/servers/" + activeServer.id + "/members")
    ]);
    const roleHtml = roles.map(role => '<div class="role-row"><span style="color:' + escapeAttr(role.color) + '">●</span><strong>' + escapeHtml(role.name) + '</strong><small>' + permissionLabel(role.permissions) + '</small></div>').join("");
    const roleOptions = roles.map(role => '<option value="' + escapeAttr(role.id) + '">' + escapeHtml(role.name) + '</option>').join("");
    const memberOptions = members.map(member => '<option value="' + escapeAttr(member.id) + '">' + escapeHtml(member.username) + ' · ' + escapeHtml(member.role) + '</option>').join("");
    openModal({
      eyebrow: "COMMUNITY SETTINGS", title: "Roles & permissions",
      description: "Create roles, set permission levels and assign roles to server members.",
      fields: '<div class="roles-list">' + (roleHtml || "<p>No roles found.</p>") + '</div><div class="modal-field"><label>NEW ROLE NAME (OPTIONAL)</label><input name="name" maxlength="32" placeholder="Moderator"></div><div class="modal-field"><label>NEW ROLE PERMISSIONS</label><select name="permissions"><option value="3">View + send messages</option><option value="7">View, send + manage channels</option><option value="11">View, send + manage roles</option><option value="15">All permissions</option></select></div><div class="modal-field"><label>ASSIGN EXISTING ROLE</label><select name="memberId"><option value="">Choose a member…</option>' + memberOptions + '</select></div><div class="modal-field"><label>ROLE</label><select name="roleId"><option value="">Choose a role…</option>' + roleOptions + '</select></div>',
      submit: "Save role settings",
      onSubmit: async values => {
        if (values.name && values.name.trim()) {
          await api("/api/servers/" + activeServer.id + "/roles", {
            method: "POST", body: JSON.stringify({ name: values.name.trim(), permissions: Number(values.permissions), color: "#a99aff" })
          });
          toast("Role created. Reopen roles to assign it.");
          return;
        }
        if (!values.memberId || !values.roleId) throw new Error("Create a role or choose a member and role to assign.");
        await api("/api/servers/" + activeServer.id + "/members/" + values.memberId + "/role", {
          method: "POST", body: JSON.stringify({ roleId: values.roleId })
        });
        toast("Member role updated.");
        refreshMembers();
      }
    });
  }

  function permissionLabel(value) {
    const labels = [];
    if (value & 1) labels.push("view");
    if (value & 2) labels.push("send");
    if (value & 4) labels.push("channels");
    if (value & 8) labels.push("roles");
    return labels.join(" · ") || "no permissions";
  }
  function escapeHtml(text) {
    return String(text).replace(/[&<>"']/g, ch => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[ch]);
  }
  function escapeAttr(text) { return escapeHtml(text); }

  function openSettings() {
    openModal({
      eyebrow: "CONNECTION", title: "Server settings",
      description: "Connect to your own hosted Glizz server. Keep localhost to use the bundled server on this PC.",
      fields: '<div class="modal-field"><label>SERVER URL</label><input name="url" value="' + escapeAttr(serverUrl) + '" placeholder="https://chat.example.com" required></div>',
      submit: "Save & reconnect",
      onSubmit: async values => {
        const next = values.url.trim().replace(/\/$/, "");
        if (!/^https?:\/\//i.test(next)) throw new Error("Use an http:// or https:// server URL.");
        serverUrl = next; localStore.setItem("glizz.server.url", next);
        await connectHub();
        const [serverItems, conversationItems] = await Promise.all([api("/api/servers"), api("/api/conversations")]);
        servers = serverItems; conversations = conversationItems; renderServers(); renderConversations();
        if (servers.length) await selectServer(servers[0]); else showWelcome();
      }
    });
  }

  async function refreshMembers() {
    const list = $("memberList");
    const active = [{ id: me.id, username: me.username, status: "online" }];
    if (activeServer) {
      try {
        const members = await api("/api/servers/" + activeServer.id + "/members");
        members.forEach(member => {
          if (member.id !== me.id) active.push({ ...member, status: presence.get(member.id) || "offline" });
        });
      } catch { }
    }
    list.innerHTML = "";
    active.forEach(person => {
      const row = document.createElement("div"); row.className = "member-row";
      const avatar = document.createElement("span"); avatar.className = "avatar mini"; avatar.textContent = initials(person.username);
      const name = document.createElement("span"); name.textContent = person.username;
      const dot = document.createElement("i"); dot.className = "status-dot";
      if (person.status === "offline") dot.style.background = "#676b87";
      if (person.status === "idle") dot.style.background = "#e7c47d";
      row.append(avatar, name, dot); list.appendChild(row);
    });
    $("onlineCount").textContent = active.filter(x => x.status !== "offline").length;
  }

  async function joinVoiceChannel(channel) {
    if (!hub || hub.state !== signalR.HubConnectionState.Connected) { toast("The server is not connected."); return; }
    if (activeVoiceChannel === channel.id) { await leaveVoiceChannel(); return; }
    if (activeVoiceChannel) await leaveVoiceChannel();
    try {
      localStream = await navigator.mediaDevices.getUserMedia({ audio: true, video: false });
      await hub.invoke("JoinVoiceChannel", channel.id);
      activeVoiceChannel = channel.id;
      $("callTitle").textContent = channel.name;
      $("callStatus").textContent = "You are connected to this voice channel.";
      $("callEyebrow").textContent = "VOICE CHANNEL";
      $("callOverlay").classList.remove("hidden");
      toast("Joined voice channel. Your microphone is live.");
    } catch (error) {
      stopLocalStream();
      toast(error.name === "NotAllowedError" ? "Microphone permission was denied." : error.message);
    }
  }

  async function leaveVoiceChannel() {
    if (activeVoiceChannel && hub) await hub.invoke("LeaveVoiceChannel", activeVoiceChannel).catch(() => {});
    for (const peer of voicePeers.values()) peer.close();
    voicePeers.clear(); activeVoiceChannel = null; stopLocalStream();
    $("remoteVideos").innerHTML = "";
    $("callOverlay").classList.add("hidden");
  }
  function stopLocalStream() {
    if (localStream) localStream.getTracks().forEach(track => track.stop());
    localStream = null;
  }
  function newPeerConnection(onIce) {
    const pc = new RTCPeerConnection({ iceServers: [{ urls: "stun:stun.l.google.com:19302" }] });
    if (localStream) localStream.getTracks().forEach(track => pc.addTrack(track, localStream));
    pc.onicecandidate = event => { if (event.candidate) onIce(event.candidate); };
    pc.ontrack = event => attachRemoteStream(event.streams[0]);
    return pc;
  }
  async function createVoicePeer(userId, username, channelId, shouldOffer) {
    if (!channelId || voicePeers.has(userId)) return;
    const pc = newPeerConnection(candidate => hub.invoke("RelayVoiceSignal", channelId, userId, { type: "ice", candidate }).catch(() => {}));
    voicePeers.set(userId, pc);
    if (shouldOffer) {
      const offer = await pc.createOffer();
      await pc.setLocalDescription(offer);
      await hub.invoke("RelayVoiceSignal", channelId, userId, { type: "description", description: pc.localDescription });
    }
    $("callStatus").textContent = "Connected · " + (voicePeers.size + 1) + " in the room";
  }
  async function handleVoiceSignal(payload) {
    if (!activeVoiceChannel || payload.channelId !== activeVoiceChannel) return;
    let pc = voicePeers.get(payload.fromUserId);
    if (!pc) {
      pc = newPeerConnection(candidate => hub.invoke("RelayVoiceSignal", payload.channelId, payload.fromUserId, { type: "ice", candidate }).catch(() => {}));
      voicePeers.set(payload.fromUserId, pc);
    }
    try {
      const signal = payload.signal;
      if (signal.type === "description") {
        await pc.setRemoteDescription(signal.description);
        if (signal.description.type === "offer") {
          const answer = await pc.createAnswer();
          await pc.setLocalDescription(answer);
          await hub.invoke("RelayVoiceSignal", payload.channelId, payload.fromUserId, { type: "description", description: pc.localDescription });
        }
      } else if (signal.type === "ice" && signal.candidate) await pc.addIceCandidate(signal.candidate);
    } catch (error) { console.warn("Voice signaling error", error); }
  }
  function removeVoicePeer(userId) {
    const peer = voicePeers.get(userId);
    if (peer) peer.close();
    voicePeers.delete(userId);
    $("callStatus").textContent = "Connected · " + (voicePeers.size + 1) + " in the room";
  }
  function attachRemoteStream(stream) {
    const hasVideo = stream.getVideoTracks().length > 0;
    const tag = hasVideo ? "video" : "audio";
    let media = Array.from($("remoteVideos").querySelectorAll("[data-stream]")).find(x => x.dataset.stream === stream.id);
    if (!media) {
      media = document.createElement(tag);
      media.dataset.stream = stream.id;
      media.autoplay = true;
      media.playsInline = true;
      $("remoteVideos").appendChild(media);
    }
    media.srcObject = stream;
    media.play().catch(() => {});
  }

  function attachLocalPreview(stream) {
    if (!stream.getVideoTracks().length) return;
    const video = document.createElement("video");
    video.dataset.local = "true";
    video.autoplay = true;
    video.muted = true;
    video.playsInline = true;
    video.srcObject = stream;
    $("remoteVideos").prepend(video);
    video.play().catch(() => {});
  }

  async function getConversationPeer(conversationId) {
    const members = await api("/api/conversations/" + encodeURIComponent(conversationId) + "/members");
    return members[0] || null;
  }
  async function startDirectCall() {
    if (activeTargetType !== "conversation" || !activeTargetId) {
      if (activeServer) {
        const firstVoice = document.querySelector(".channel-item.voice");
        if (firstVoice) { firstVoice.click(); return; }
      }
      toast("Open a direct or group chat first, or join a voice channel."); return;
    }
    try {
      const target = await getConversationPeer(activeTargetId);
      if (!target) { toast("No one else is in this conversation yet."); return; }
      callTargetId = target.id;
      pendingDirectIce = [];
      localStream = await navigator.mediaDevices.getUserMedia({ audio: true, video: true });
      attachLocalPreview(localStream);
      callPeer = newPeerConnection(candidate => hub.invoke("SendCallSignal", callTargetId, { type: "ice", candidate }).catch(() => {}));
      const offer = await callPeer.createOffer();
      await callPeer.setLocalDescription(offer);
      await hub.invoke("SendCallSignal", callTargetId, { type: "offer", description: callPeer.localDescription });
      $("callTitle").textContent = "Calling " + target.username;
      $("callStatus").textContent = "Waiting for them to answer…";
      $("callEyebrow").textContent = "OUTGOING CALL";
      $("callOverlay").classList.remove("hidden");
    } catch (error) {
      stopLocalStream();
      toast(error.name === "NotAllowedError" ? "Camera or microphone permission was denied." : error.message);
    }
  }
  async function handleCallSignal(payload) {
    const signal = payload.signal || {};
    if (signal.type === "hangup") {
      finishDirectCall(false); toast(payload.fromUsername + " ended the call."); return;
    }
    if (signal.type === "offer") {
      pendingCall = payload;
      $("callTitle").textContent = payload.fromUsername + " is calling";
      $("callStatus").textContent = "Incoming voice & video call";
      $("callEyebrow").textContent = "INCOMING CALL";
      $("callOverlay").classList.remove("hidden");
      showIncomingCallActions();
      return;
    }
    if (signal.type === "answer" && callPeer) {
      await callPeer.setRemoteDescription(signal.description).catch(console.warn);
      for (const candidate of pendingDirectIce) await callPeer.addIceCandidate(candidate).catch(() => {});
      pendingDirectIce = [];
    } else if (signal.type === "ice" && signal.candidate) {
      if (callPeer && callPeer.remoteDescription) await callPeer.addIceCandidate(signal.candidate).catch(() => {});
      else pendingDirectIce.push(signal.candidate);
    }
  }
  function showIncomingCallActions() {
    const row = document.querySelector(".call-actions");
    row.innerHTML = '<button id="acceptCallButton" class="call-control">✓</button><button id="declineCallButton" class="call-control end-call">×</button>';
    $("acceptCallButton").addEventListener("click", acceptCall);
    $("declineCallButton").addEventListener("click", () => {
      if (pendingCall) hub.invoke("SendCallSignal", pendingCall.fromUserId, { type: "hangup" }).catch(() => {});
      pendingCall = null; $("callOverlay").classList.add("hidden"); resetCallButtons();
    });
  }
  async function acceptCall() {
    if (!pendingCall) return;
    try {
      callTargetId = pendingCall.fromUserId;
      pendingDirectIce = [];
      localStream = await navigator.mediaDevices.getUserMedia({ audio: true, video: true });
      attachLocalPreview(localStream);
      callPeer = newPeerConnection(candidate => hub.invoke("SendCallSignal", callTargetId, { type: "ice", candidate }).catch(() => {}));
      await callPeer.setRemoteDescription(pendingCall.signal.description);
      for (const candidate of pendingDirectIce) await callPeer.addIceCandidate(candidate).catch(() => {});
      pendingDirectIce = [];
      const answer = await callPeer.createAnswer();
      await callPeer.setLocalDescription(answer);
      await hub.invoke("SendCallSignal", callTargetId, { type: "answer", description: callPeer.localDescription });
      pendingCall = null; $("callTitle").textContent = "In a call";
      $("callStatus").textContent = "Connected with your friend"; resetCallButtons();
    } catch (error) {
      stopLocalStream();
      toast(error.name === "NotAllowedError" ? "Camera or microphone permission was denied." : error.message);
      $("callOverlay").classList.add("hidden");
    }
  }
  function resetCallButtons() {
    const row = document.querySelector(".call-actions");
    row.innerHTML = '<button id="muteCallButton" class="call-control">♩</button><button id="videoCallButton" class="call-control">▣</button><button id="endCallButton" class="call-control end-call">×</button>';
    $("muteCallButton").addEventListener("click", toggleMute);
    $("videoCallButton").addEventListener("click", toggleVideo);
    $("endCallButton").addEventListener("click", () => {
      if (activeVoiceChannel) leaveVoiceChannel(); else finishDirectCall(true);
    });
  }
  function toggleMute() {
    const track = localStream?.getAudioTracks()[0];
    if (!track) return;
    track.enabled = !track.enabled;
    $("muteCallButton").style.background = track.enabled ? "rgba(255,255,255,.08)" : "#a95e78";
  }
  async function toggleVideo() {
    const track = localStream?.getVideoTracks()[0];
    if (track) {
      track.enabled = !track.enabled;
      $("videoCallButton").style.background = track.enabled ? "rgba(255,255,255,.08)" : "#a95e78"; return;
    }
    try {
      const videoStream = await navigator.mediaDevices.getUserMedia({ video: true });
      const videoTrack = videoStream.getVideoTracks()[0];
      if (callPeer) callPeer.addTrack(videoTrack, videoStream);
      if (localStream) localStream.addTrack(videoTrack);
      $("videoCallButton").style.background = "#a95e78";
    } catch (error) { toast(error.name === "NotAllowedError" ? "Camera permission was denied." : error.message); }
  }
  function finishDirectCall(notify) {
    if (notify && callTargetId && hub) hub.invoke("SendCallSignal", callTargetId, { type: "hangup" }).catch(() => {});
    if (callPeer) callPeer.close();
    callPeer = null; callTargetId = null; pendingCall = null; pendingDirectIce = [];
    stopLocalStream(); $("remoteVideos").innerHTML = "";
    $("callOverlay").classList.add("hidden"); resetCallButtons();
  }

  function openEmojiPicker() {
    const picker = $("emojiPicker");
    const emojis = ["😀","😂","🥹","😍","🥰","😎","🤩","😭","🔥","✨","💜","💙","💚","❤️","🙌","👏","🎉","👀","🤝","☕","🌙","⭐","🫶","🚀"];
    picker.innerHTML = "";
    emojis.forEach(emoji => {
      const button = document.createElement("button"); button.type = "button"; button.textContent = emoji;
      button.addEventListener("click", () => { $("messageInput").value += emoji; $("messageInput").focus(); picker.classList.add("hidden"); });
      picker.appendChild(button);
    });
    picker.classList.toggle("hidden");
  }
  function logout() {
    if (hub) hub.stop().catch(() => {});
    if (activeVoiceChannel) leaveVoiceChannel().catch(() => {});
    setToken(""); me = null; activeServer = null; activeTargetId = null; showAuth();
    toast("You have signed out.");
  }
  function filterSidebar() {
    const q = $("quickSearch").value.toLowerCase();
    document.querySelectorAll(".channel-item,.conversation-item").forEach(item => {
      item.style.display = item.textContent.toLowerCase().includes(q) ? "" : "none";
    });
  }

  function attachEvents() {
    document.querySelectorAll("[data-auth-mode]").forEach(button => button.addEventListener("click", () => updateAuthMode(button.dataset.authMode)));
    $("authForm").addEventListener("submit", submitAuth);
    $("createServerButton").addEventListener("click", createServer);
    $("welcomeCreateServer").addEventListener("click", createServer);
    $("createChannelButton").addEventListener("click", createChannel);
    $("workspaceMenuButton").addEventListener("click", showInviteCode);
    $("createGroupButton").addEventListener("click", createGroup);
    $("joinServerButton").addEventListener("click", joinServer);
    $("rolesButton").addEventListener("click", () => showRoles().catch(error => toast(error.message)));
    $("settingsButton").addEventListener("click", openSettings);
    $("logoutButton").addEventListener("click", logout);
    $("modalClose").addEventListener("click", () => $("modalLayer").classList.add("hidden"));
    $("modalLayer").addEventListener("click", event => { if (event.target === $("modalLayer")) $("modalLayer").classList.add("hidden"); });
    $("modalForm").addEventListener("submit", event => event.preventDefault());
    $("messageInput").addEventListener("input", event => {
      const input = event.target; input.style.height = "auto";
      input.style.height = Math.min(input.scrollHeight, 130) + "px"; onTyping();
    });
    $("messageInput").addEventListener("keydown", event => {
      if (event.key === "Enter" && !event.shiftKey) { event.preventDefault(); $("composer").requestSubmit(); }
    });
    $("composer").addEventListener("submit", sendMessage);
    $("emojiButton").addEventListener("click", openEmojiPicker);
    $("gifButton").addEventListener("click", () => toast("File attachments are planned for a future Glizz update."));
    $("quickSearch").addEventListener("input", filterSidebar);
    $("membersButton").addEventListener("click", () => $("memberSidebar").classList.toggle("hidden"));
    $("callButton").addEventListener("click", startDirectCall);
    $("callClose").addEventListener("click", () => {
      if (activeVoiceChannel) leaveVoiceChannel(); else finishDirectCall(true);
    });
    $("endCallButton").addEventListener("click", () => {
      if (activeVoiceChannel) leaveVoiceChannel(); else finishDirectCall(true);
    });
    $("muteCallButton").addEventListener("click", toggleMute);
    $("videoCallButton").addEventListener("click", toggleVideo);
    $("homeButton").addEventListener("click", () => {
      $("homeButton").classList.add("active"); activeServer = null; activeTargetId = null;
      $("workspaceTitle").textContent = "Messages";
      $("channelList").innerHTML = '<div class="sidebar-hint">Choose a community</div>';
      showWelcome();
    });
  }

  attachEvents();
  updateAuthMode("login");
  setConnection("offline", "Not connected");
  restoreSession();
})();