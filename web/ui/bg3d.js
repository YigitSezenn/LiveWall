// Arayüzün arka planı: "ortam ışığı".
// Seçili duvar kağıdının kendisi arayüzü aydınlatır (YouTube'un ambient modundaki gibi):
// görüntü çok küçük bir tuvale indirilir (sadece baskın renkler kalır), sonra yavaşça kayan,
// nefes alan bir ışık olarak çizilir. Seçim değişince eski ışık yenisine karışır.
// Dijital degrade yerine baskı hissi: ince film greni ve sıralı (Bayer) titreme.
// Tek bir WebGL2 çizimi; Three.js yok, yarım çözünürlük, 30 FPS.

const VERT = `#version 300 es
in vec2 p; out vec2 uv;
void main(){ uv = p * 0.5 + 0.5; gl_Position = vec4(p, 0.0, 1.0); }`;

const FRAG = `#version 300 es
precision highp float;
in vec2 uv; out vec4 o;
uniform sampler2D uA, uB;       // önceki ve yeni görüntü (küçültülmüş)
uniform float uMix, uHas, uTime, uPulse, uAspect;
uniform vec3 uC1, uC2;          // görüntü yokken vurgu renkleri
uniform vec2 uMouse;

float hash(vec2 p){ p = fract(p * vec2(443.897, 441.423)); p += dot(p, p.yx + 19.19); return fract((p.x + p.y) * p.x); }
float noise(vec2 p){ vec2 i = floor(p), f = fract(p); f = f * f * (3.0 - 2.0 * f);
  return mix(mix(hash(i), hash(i + vec2(1, 0)), f.x), mix(hash(i + vec2(0, 1)), hash(i + vec2(1, 1)), f.x), f.y); }

// 4x4 Bayer matrisi: düz renk alanlarını matbaa benzeri ince bir dokuya çevirir
float bayer(vec2 p){
  ivec2 q = ivec2(mod(p, 4.0));
  int m[16] = int[16](0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5);
  return float(m[q.x + q.y * 4]) / 16.0 - 0.5;
}

vec3 light(sampler2D t, vec2 q){
  // Işık kaynağı ekranı biraz taşan bir "pencere" gibi; kenarlarda kendi rengi devam eder
  return texture(t, clamp((q - 0.5) * vec2(0.82, 0.9) + 0.5, 0.0, 1.0)).rgb;
}

void main(){
  float t = uTime;
  // Alan bükme: ışık kumaştan geçiyormuş gibi çok yavaş dalgalanır
  vec2 w = vec2(noise(uv * 1.7 + t * 0.035), noise(uv * 1.7 - t * 0.03 + 7.3)) - 0.5;
  vec2 q = uv + w * 0.16 + uMouse * vec2(-0.025, 0.02);

  vec3 img = mix(light(uA, q), light(uB, q), uMix);
  // Görüntü yoksa iki vurgu renginden yumuşak ışık havuzları
  float pool = smoothstep(0.85, 0.1, distance(q, vec2(0.28 + 0.05 * sin(t * 0.07), 0.82)));
  float pool2 = smoothstep(0.9, 0.1, distance(q, vec2(0.85, 0.7 + 0.05 * cos(t * 0.05))));
  vec3 acc = uC1 * pool * 0.55 + uC2 * pool2 * 0.4;
  vec3 col = mix(acc, img, uHas);

  // Doygunluğu biraz artır, sonra karart: ışık gibi dursun, resim gibi değil
  float l = dot(col, vec3(0.299, 0.587, 0.114));
  col = mix(vec3(l), col, 1.25);
  col *= 0.5;

  // Uygula: merkezden bir ışık kabarması
  col *= 1.0 + 0.5 * exp(-uPulse * 1.6) * smoothstep(1.0, 0.0, distance(uv, vec2(0.5, 0.55)) * 1.4);

  // Aşağıya ve kenarlara doğru koyu: arayüz metni her zaman okunaklı
  col *= mix(0.32, 1.0, smoothstep(0.0, 0.8, uv.y));
  vec2 v = (uv - 0.5) * vec2(uAspect, 1.0);
  col *= 1.0 - smoothstep(0.35, 1.25, length(v)) * 0.75;
  col += vec3(0.018, 0.02, 0.032);

  // Gren (her kare değişir) + Bayer titreme, 40 seviyeye nicemleme
  vec2 px = gl_FragCoord.xy;
  col += (hash(px + fract(t) * 91.0) - 0.5) * 0.028;
  float levels = 40.0;
  col = floor(col * levels + 0.5 + bayer(px) * 0.9) / levels;

  o = vec4(clamp(col, 0.0, 1.0), 1.0);
}`;

const SAMPLE_W = 48;   // görüntü bu kadar küçültülür: sadece ışık kalır

export function createBackground(canvas) {
  const noop = { setAccent() {}, setImage() {}, pulse() {}, setCalm() {}, setActive() {} };
  const gl = canvas.getContext('webgl2', { antialias: false, alpha: false, powerPreference: 'low-power' });
  if (!gl) return noop;

  let prog, U, tex, cur = 0, lastImg = null, lost = false;

  const sh = (type, src) => {
    const s = gl.createShader(type);
    gl.shaderSource(s, src);
    gl.compileShader(s);
    if (!gl.getShaderParameter(s, gl.COMPILE_STATUS)) throw new Error(gl.getShaderInfoLog(s));
    return s;
  };
  const makeTex = () => {
    const t = gl.createTexture();
    gl.bindTexture(gl.TEXTURE_2D, t);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.LINEAR);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
    gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, 1, 1, 0, gl.RGBA, gl.UNSIGNED_BYTE, new Uint8Array([6, 7, 13, 255]));
    return t;
  };

  /** GL kaynaklarını kurar; GPU sıfırlanınca (sürücü güncellemesi, uyku) yeniden çağrılır. */
  function setup() {
    prog = gl.createProgram();
    gl.attachShader(prog, sh(gl.VERTEX_SHADER, VERT));
    gl.attachShader(prog, sh(gl.FRAGMENT_SHADER, FRAG));
    gl.linkProgram(prog);
    if (!gl.getProgramParameter(prog, gl.LINK_STATUS)) throw new Error(gl.getProgramInfoLog(prog));
    gl.useProgram(prog);

    gl.bindBuffer(gl.ARRAY_BUFFER, gl.createBuffer());
    gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([-1, -1, 3, -1, -1, 3]), gl.STATIC_DRAW);
    const loc = gl.getAttribLocation(prog, 'p');
    gl.enableVertexAttribArray(loc);
    gl.vertexAttribPointer(loc, 2, gl.FLOAT, false, 0, 0);

    U = {};
    for (const n of ['uA', 'uB', 'uMix', 'uHas', 'uTime', 'uPulse', 'uAspect', 'uC1', 'uC2', 'uMouse'])
      U[n] = gl.getUniformLocation(prog, n);
    gl.uniform1i(U.uA, 0);
    gl.uniform1i(U.uB, 1);
    tex = [makeTex(), makeTex()];
    cur = 0;
  }
  try {
    setup();
  } catch (e) {
    console.warn('Arka plan kapatıldı:', e.message);
    return noop;
  }

  // tex[cur] şu an görünen, tex[1-cur] eskisi

  // Küçük tuval: görüntü buraya bulanık çizilir, sonra dokuya yüklenir
  const small = document.createElement('canvas');
  const sctx = small.getContext('2d');

  const st = {
    mix: 1, has: 0, hasTarget: 0, pulse: 10, t: Math.random() * 100,
    c1: [0.55, 0.49, 1], c2: [0.31, 0.84, 1], tc1: [0.55, 0.49, 1], tc2: [0.31, 0.84, 1],
    mouse: [0, 0], tmouse: [0, 0], calm: false, active: true, dirty: true, imgKey: undefined
  };

  const hex = h => {
    const m = /^#?([\da-f]{2})([\da-f]{2})([\da-f]{2})/i.exec(h || '');
    return m ? [1, 2, 3].map(i => parseInt(m[i], 16) / 255) : [0.5, 0.5, 0.5];
  };

  addEventListener('pointermove', e => {
    st.tmouse[0] = e.clientX / innerWidth - 0.5;
    st.tmouse[1] = e.clientY / innerHeight - 0.5;
  });

  function resize() {
    // Yumuşak ışık için yarım çözünürlük yeterli; gren de bu ölçekte film gibi durur
    canvas.width = Math.max(2, Math.round(innerWidth * 0.5));
    canvas.height = Math.max(2, Math.round(innerHeight * 0.5));
    gl.viewport(0, 0, canvas.width, canvas.height);
    gl.uniform1f(U.uAspect, innerWidth / innerHeight);
    st.dirty = true;
  }
  addEventListener('resize', resize);
  resize();

  canvas.addEventListener('webglcontextlost', e => { e.preventDefault(); lost = true; });
  canvas.addEventListener('webglcontextrestored', () => {
    try {
      setup();
      resize();
      lost = false;
      st.has = 0;
      if (lastImg) upload(lastImg);
    } catch (e) { console.warn('Arka plan geri yüklenemedi:', e.message); }
  });

  function upload(img) {
    lastImg = img;
    const h = Math.max(1, Math.round(SAMPLE_W * img.naturalHeight / img.naturalWidth));
    small.width = SAMPLE_W;
    small.height = h;
    sctx.filter = 'blur(2px)';
    sctx.drawImage(img, -2, -2, SAMPLE_W + 4, h + 4);
    // Geçiş yarıdaysa o an baskın olan görüntü "eski" sayılır
    if (st.mix >= 0.5) cur = 1 - cur;
    gl.bindTexture(gl.TEXTURE_2D, tex[cur]);
    gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, small);
    if (st.has === 0) {               // ilk görüntü: karışacak eski bir şey yok
      gl.bindTexture(gl.TEXTURE_2D, tex[1 - cur]);
      gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, small);
    }
    st.mix = 0;
    st.hasTarget = 1;
    st.dirty = true;
  }

  function setImage(url) {
    if (url === st.imgKey) return;
    st.imgKey = url;
    if (!url) { st.hasTarget = 0; st.dirty = true; return; }
    const img = new Image();
    img.crossOrigin = 'anonymous';
    img.onload = () => { if (st.imgKey === url) upload(img); };
    img.onerror = () => { if (st.imgKey === url) { st.hasTarget = 0; st.dirty = true; } };
    img.src = url;
  }

  let last = performance.now();
  function frame(now) {
    requestAnimationFrame(frame);
    if (!st.active || document.hidden || lost) { last = now; return; }
    if (now - last < 33) return;             // 30 FPS: ışık yavaş hareket ediyor
    const dt = Math.min(0.1, (now - last) / 1000);
    last = now;

    const k = 1 - Math.exp(-dt * 3);
    let moving = false;
    for (const [c, tc] of [[st.c1, st.tc1], [st.c2, st.tc2]])
      for (let i = 0; i < 3; i++) {
        const d = tc[i] - c[i];
        if (Math.abs(d) > 0.002) { c[i] += d * k; moving = true; } else c[i] = tc[i];
      }
    if (st.mix < 1) { st.mix = Math.min(1, st.mix + dt * (st.calm ? 3 : 0.9)); moving = true; }
    if (st.has !== st.hasTarget) {
      const d = st.hasTarget - st.has;
      st.has += Math.sign(d) * Math.min(Math.abs(d), dt * 1.2);
      moving = true;
    }
    if (st.pulse < 6) { st.pulse += dt * 1.4; moving = true; }

    // Sakin modda sadece bir şey değişince çiz
    if (st.calm && !moving && !st.dirty) return;
    st.dirty = false;

    if (!st.calm) {
      st.t += dt;
      st.mouse[0] += (st.tmouse[0] - st.mouse[0]) * k;
      st.mouse[1] += (st.tmouse[1] - st.mouse[1]) * k;
    }

    gl.activeTexture(gl.TEXTURE0); gl.bindTexture(gl.TEXTURE_2D, tex[1 - cur]);
    gl.activeTexture(gl.TEXTURE1); gl.bindTexture(gl.TEXTURE_2D, tex[cur]);
    gl.uniform1f(U.uMix, st.mix);
    gl.uniform1f(U.uHas, st.has);
    gl.uniform1f(U.uTime, st.t);
    gl.uniform1f(U.uPulse, st.pulse);
    gl.uniform3fv(U.uC1, st.c1);
    gl.uniform3fv(U.uC2, st.c2);
    gl.uniform2f(U.uMouse, st.mouse[0], st.mouse[1]);
    gl.drawArrays(gl.TRIANGLES, 0, 3);
  }
  requestAnimationFrame(frame);

  return {
    setAccent(a, b) { st.tc1 = hex(a); st.tc2 = hex(b || a); },
    setImage,
    pulse() { st.pulse = 0; },
    setCalm(v) { st.calm = v; st.dirty = true; },
    setActive(v) { st.active = v; st.dirty = true; }
  };
}
