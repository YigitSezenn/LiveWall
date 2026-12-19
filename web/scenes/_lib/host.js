// LiveWall sahne çalışma ortamı: özellikler (renk/hız...), fare, FPS sınırı ve döngü.
// Özellikler üç yoldan gelir: adresin #'inden (ilk kare), chrome.webview mesajından (masaüstü)
// ve window.postMessage'dan (arayüzdeki önizleme iframe'i).

export function hexToRgb(hex) {
  const h = String(hex || '#ffffff').replace('#', '');
  const n = parseInt(h.length === 3 ? h.split('').map(c => c + c).join('') : h, 16) || 0;
  return [((n >> 16) & 255) / 255, ((n >> 8) & 255) / 255, (n & 255) / 255];
}

export function createHost(defaults = {}) {
  const props = { ...defaults };
  const listeners = [];
  const mouse = { x: 0.5, y: 0.5, tx: 0.5, ty: 0.5, inside: false, down: false, active: false, influence: 0 };
  let fps = 60;
  let mouseEnabled = true;
  let preview = false;

  function apply(p) {
    if (!p || typeof p !== 'object') return;
    for (const [k, v] of Object.entries(p)) {
      if (k === '_fps') fps = Math.max(10, Math.min(240, Number(v) || 60));
      else if (k === '_mouse') mouseEnabled = v !== false;
      else if (k === '_preview') preview = !!v;
      else props[k] = v;
    }
    for (const f of listeners) f(props);
  }

  try {
    const raw = decodeURIComponent(location.hash.slice(1));
    if (raw.startsWith('{')) {
      const m = JSON.parse(raw);
      apply(m.props || m);
    }
  } catch { /* adres boş ya da bozuk: varsayılanlar */ }

  let snapshot = null; // { w, h, reply } — bir sonraki karede tuvalin görüntüsü
  const onMessage = (d, source) => {
    if (!d) return;
    if (d.type === 'props') apply(d.props);
    else if (d.type === 'snapshot') snapshot = { w: d.w || 640, h: d.h || 360, reply: source };
  };
  if (window.chrome && chrome.webview) chrome.webview.addEventListener('message', e => onMessage(e.data, null));
  window.addEventListener('message', e => onMessage(e.data, e.source));

  window.addEventListener('pointermove', e => {
    mouse.tx = e.clientX / innerWidth;
    mouse.ty = e.clientY / innerHeight;
    mouse.inside = true;
  });
  window.addEventListener('pointerdown', () => { mouse.down = true; });
  window.addEventListener('pointerup', () => { mouse.down = false; });
  document.addEventListener('mouseleave', () => { mouse.inside = false; mouse.down = false; });
  window.addEventListener('blur', () => { mouse.inside = false; });
  window.addEventListener('livewall-mouse', e => {
    if (!e.detail.inside) { mouse.inside = false; mouse.down = false; }
  });

  function loop(fn) {
    let last = performance.now();
    let t = 0;
    function frame(now) {
      requestAnimationFrame(frame);
      const minDt = 1000 / fps;
      if (now - last < minDt - 1.5) return;
      const dt = Math.min(0.1, (now - last) / 1000);
      last = now;

      const k = 1 - Math.exp(-dt * 7);
      mouse.x += (mouse.tx - mouse.x) * k;
      mouse.y += (mouse.ty - mouse.y) * k;
      mouse.active = mouseEnabled && props.mouse !== false && mouse.inside;
      mouse.influence += ((mouse.active ? 1 : 0) - mouse.influence) * (1 - Math.exp(-dt * 3));

      t += dt * (Number(props.speed) || 1);
      fn(t, dt);

      // Önizleme görüntüsü: çizimle aynı karede alınmalı (WebGL tamponu sonra temizlenir)
      if (snapshot) {
        const src = document.querySelector('canvas');
        const c = document.createElement('canvas');
        c.width = snapshot.w; c.height = snapshot.h;
        const sw = src.width, sh = src.height, k = Math.max(c.width / sw, c.height / sh);
        c.getContext('2d').drawImage(src, (c.width - sw * k) / 2, (c.height - sh * k) / 2, sw * k, sh * k);
        (snapshot.reply || parent).postMessage({ type: 'snapshot', data: c.toDataURL('image/jpeg', 0.86) }, '*');
        snapshot = null;
      }
    }
    requestAnimationFrame(frame);
  }

  return {
    props,
    mouse,
    get preview() { return preview; },
    /** Önizlemede (küçük iframe) piksel oranını düşür. */
    pixelRatio: () => (preview ? 0.75 : Math.min(devicePixelRatio || 1, 1.5)),
    onProps(f) { listeners.push(f); f(props); },
    loop
  };
}

/** Tam ekran shader sahnesi kurar (tek üçgen, ortak uniform'lar). */
export function shaderScene(THREE, host, fragmentShader, extraUniforms = {}) {
  const renderer = new THREE.WebGLRenderer({ antialias: false, powerPreference: 'high-performance' });
  document.body.appendChild(renderer.domElement);

  const uniforms = {
    uTime: { value: 0 },
    uRes: { value: new THREE.Vector2(1, 1) },
    uMouse: { value: new THREE.Vector2(0.5, 0.5) },
    uMouseOn: { value: 0 },
    ...extraUniforms
  };

  const geo = new THREE.BufferGeometry();
  geo.setAttribute('position', new THREE.Float32BufferAttribute([-1, -1, 0, 3, -1, 0, -1, 3, 0], 3));
  const mat = new THREE.RawShaderMaterial({
    uniforms,
    vertexShader: `precision highp float; attribute vec3 position; varying vec2 vUv;
      void main(){ vUv = position.xy * 0.5 + 0.5; gl_Position = vec4(position, 1.0); }`,
    fragmentShader: 'precision highp float;\nvarying vec2 vUv;\nuniform float uTime; uniform vec2 uRes; uniform vec2 uMouse; uniform float uMouseOn;\n' + fragmentShader
  });
  const scene = new THREE.Scene();
  const mesh = new THREE.Mesh(geo, mat);
  mesh.frustumCulled = false;
  scene.add(mesh);
  const camera = new THREE.Camera();

  function resize() {
    renderer.setPixelRatio(host.pixelRatio());
    renderer.setSize(innerWidth, innerHeight, false);
    renderer.getDrawingBufferSize(uniforms.uRes.value);
  }
  addEventListener('resize', resize);
  resize();

  return {
    renderer,
    uniforms,
    resize,
    render(t) {
      uniforms.uTime.value = t;
      uniforms.uMouse.value.set(host.mouse.x, 1 - host.mouse.y);
      uniforms.uMouseOn.value = host.mouse.influence;
      renderer.render(scene, camera);
    }
  };
}
