# LiveWall

Windows için hafif canlı duvar kağıdı uygulaması (C# / WPF / .NET 8), Wallpaper Engine'in
arayüz ve çalışma mantığından esinlenir.

## Çalıştırma

Gereksinim: Windows 10/11 + [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
(Web duvar kağıtları için WebView2 Runtime; Windows 11'de hazır gelir.)

```
dotnet run -c Release
```

## Özellikler

**Arayüz (v1.0: WebView2 + HTML/CSS + Three.js)**
- Çerçevesiz pencere; sekmeler: Yüklü, Keşfet, Çevrimiçi, Oynatma listeleri, Ayarlar
- Ortam ışığı arka planı: seçili duvar kağıdının kendisi arayüzü aydınlatır (YouTube'un ambient
  modu gibi; görüntü 48 piksele indirilip yavaşça kayan ışık olarak çizilir), üstünde ince gren ve
  Bayer titreme. Tek WebGL2 shader, yarım çözünürlük, 30 FPS.
- Kartlar fareyle 3D eğilir; üzerinde bekleyince video/sahne canlı önizleme oynar
- Sağ panel: eğik, yansımalı canlı önizleme ekranı + özellikler (yerleşim, ses, hız, sahne ayarları)
- Keşfet: hazır sahneler 3D halkada; fareyle sağa sola sürükle, tekerlekle çevir, tıkla
- Sağ tık menüsü, yeniden adlandırma (başlığa çift tık), sürükle-bırak ekleme
- Monitör seçici (birden fazla monitör varsa): her monitöre ayrı duvar kağıdı

**Duvar kağıdı türleri**
- Video: mp4 (H.264), m4v, mov, mkv, webm
- Resim: jpg, png, bmp
- Web: .html dosyası veya http/https adresi (WebView2)
- Sahne: uygulamayla gelen 10 canlı 3D/shader duvar kağıdı (Galaksi, Kutup Işıkları, Neon Ufuk,
  Okyanus, Yağmurlu Cam, Parçacık Ağı, Kristal Çekirdek, Ateş Böcekleri ve anime tarzı iki özgün
  sahne: **Sakura Gecesi**, **Yaz Akşamı**); renk, hız, yoğunluk ayarlanır

**Steam Atölyesi** (Atölye sekmesi): Steam'in kendi Wallpaper Engine Atölyesi sayfası uygulamanın içinde
açılır (ayrı bir WebView2; geri/ileri/yenile/ana sayfa düğmeleriyle). API anahtarı gerekmez: Steam'e bu
sayfada giriş yapılır (oturum hatırlanır) ve "Abone ol"a doğrudan basılır. Dosyayı Steam istemcisi indirir;
LiveWall Atölye klasörünü (`steamapps\workshop\content\431960`) izler ve yeni gelen video/web öğesini
kütüphaneye kendisi ekler. "İndirilenleri içe aktar" önceki abonelikleri ekler. Sayfa sadece Steam alan
adlarında gezinir, dış bağlantılar varsayılan tarayıcıda açılır. Wallpaper Engine'in "scene" türü kendi
paket biçiminde olduğu için oynatılamaz; abonelik için Steam hesabında Wallpaper Engine olmalı.

**Arka plan müziği**: dört klasik kayıt (Satie, Chopin, Bach, Beethoven; kamu malı / CC0,
Wikimedia Commons'tan). Alt çubuktaki düğmeyle duraklat/sürdür, tepsiden ya da Ayarlar > Müzik'ten
açılır/kapanır, parça seçilir; pencere kapalıyken tepside
çalmaya devam eder, tam ekran bir uygulama açılınca kısılarak durur. Kayıtlar `web/music/` içinde.

**Fare etkileşimi**: imleç masaüstündeyken (bir pencerenin üstünde değil) sahneler ve web duvar
kağıtları imleci takip eder, tıklamaları alır. Sıradan HTML duvar kağıtlarına normal `mousemove` /
`click` olayı olarak iletilir. Ayarlar'dan kapatılabilir; duvar kağıdı duraklayınca yoklama da durur.

**Oynatma listeleri**: süre aralığı (dakika), karışık sıra. "Sonraki" düğmesi listede bir sonrakine,
liste yoksa kütüphanedeki bir sonraki duvar kağıdına geçer.

**Performans kuralları (her biri: Devam et / Duraklat / Durdur)**
- Başka uygulama tam ekranken (varsayılan: Duraklat)
- Başka uygulama ekranı kaplayacak şekilde büyütüldüğünde
- Başka uygulama odaktayken
- Pille çalışırken

Kurallar monitör bazında işler: oyun 1. monitördeyse sadece o monitör duraklar.
"Durdur" içeriği bellekten tamamen atar (web duvar kağıdında WebView2 süreçleri kapanır).

**Düşük kaynak kullanımı**
- Ana pencere kapanınca arayüz ve küçük resimler bellekten atılır, uygulama tepside kalır.
- Resimler monitör çözünürlüğünde çözülür.
- 2 saniyede bir çalışan çok hafif bir kontrol dışında arka plan işi yok.
- WebView2 sadece web duvar kağıdı seçilince yüklenir.

## Masaüstüne yerleşme (Windows 11 24H2+ dahil)

24H2'den itibaren ikonlar Progman içinde duruyor ve sıradan bir alt pencere çizilmiyor.
LiveWall pencereyi "layered" yapıp Progman'a bağlar ve ikon katmanının hemen arkasına koyar.
Eski yapıda (Win 10, Win 11 23H2 ve öncesi) klasik WorkerW yöntemini kullanır.
Hangi yapının algılandığı günlükte yazar.

Sorun olursa: **Ayarlar → Günlük dosyasını aç**. Orada işletim sistemi sürümü, algılanan yapı
ve pencerenin görünür olup olmadığı yazıyor.

İpucu: Windows'ta masaüstü ikonları kapalıysa (sağ tık → Görünüm → Masaüstü simgelerini göster)
24H2'de duvar kağıdı uygulamaları bozulabiliyor; ikonları açık tut.

## Yeni sahne eklemek

`web/scenes/<kimlik>/` klasörüne üç dosya koy:
- `index.html`: tam ekran çizen sayfa. `../_lib/host.js` içindeki `createHost(varsayılanlar)`
  özellikleri, fareyi (`host.mouse`) ve FPS sınırlı döngüyü (`host.loop`) verir.
- `scene.json`: `title`, `description`, `tags`, `gradient`, `props` (tür: `color`, `slider`, `bool`).
- `preview.jpg`: 640×360 önizleme.

## Geliştirme

Arayüz `web/ui` altında, derleme adımı yok. Hata ayıklamak için:
```
set LIVEWALL_DEVTOOLS=1
set WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS=--remote-debugging-port=9222
```
sonra `http://localhost:9222` adresinden arayüz ve sahne sayfaları incelenebilir.

## Dosyalar
- Ayarlar: `%AppData%\LiveWall\settings.json`
- Kütüphane ve listeler: `%AppData%\LiveWall\library.json` (dosyaları kopyalamaz, sadece yolları tutar)
- Günlük: `%AppData%\LiveWall\log.txt`

## Yayınlama
```
dotnet publish -c Release -r win-x64 --self-contained false -o publish
```

## Bilinen sınırlar
- Video çözme Windows Media Foundation ile yapılır; H.264 mp4 en sorunsuzudur.
- Windows 11 24H2+'da duvar kağıdı penceresi Progman altına katmanlı alt pencere olarak konur.
  Bu yapıda WPF'in kendi çizdiği hiçbir şey (MediaElement, Image) görünmez; sadece alt pencereler
  görünür. Bu yüzden video ve resim de WebView2 içindeki `web/player/` sayfasıyla oynatılır
  (dosyanın klasörü `https://file.livewall/` adına eşlenir, Chromium donanım çözümlemesi kullanılır).
- Web duvar kağıdı duraklatılınca (kullanıcı veya otomatik) görüntü siyaha döner, çünkü
  WebView2'yi askıya almak için gizlemek gerekir. "Devam et" deyince geri gelir.
- Kilit ekranı duvar kağıdı bu yöntemle yapılamaz.
- Atölye içeriği sadece senin Steam aboneliklerinden gelir; LiveWall Steam'den kendisi dosya indirmez.
- Arayüz ikonları: Lucide (github.com/lucide-icons/lucide, ISC lisansı).
