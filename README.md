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
- Kartlar: üzerine gelince büyüyüp öne çıkar, fareyi yaylı hareketle takip ederek eğilir (görüntü paralaksla
  kayar, kenarda ışık çizgisi, altta renkli gölge); komşu kartlar geri çekilip uzağa itilir. Bekleyince
  video/sahne canlı önizleme oynar. "Hareketi azalt" açıkken kapalıdır.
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


**Çevrimiçi sekmesi**: Pixabay'in video sayfası uygulamanın içinde açılır (geri/ileri/yenile/ana sayfa düğmeleriyle).
Hesap ya da API anahtarı gerekmez. Sitede "Download"a basınca LiveWall dosyayı `Videolar\LiveWall` klasörüne
indirir, sayfadaki bağlantıdan videonun adını bulur ve kütüphaneye ekler; ilerleme üst çubukta görünür.
Çerez bandında otomatik olarak "Tümünü reddet" seçilir. Sayfa sadece pixabay.com'da gezinir, dış bağlantılar
varsayılan tarayıcıda açılır. Pixabay lisansı videoların ücretsiz kullanımına izin verir.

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

## Kurulum dosyası

`dist\LiveWall-Setup-<sürüm>.exe`: tek dosyalık kurulum. .NET kurulu olmasını gerektirmez (uygulama kendi
çalışma zamanıyla gelir). Yönetici izni istemeden kullanıcıya kurulur; Başlat menüsü kısayolu, isteğe bağlı
masaüstü kısayolu ve "Windows açılınca başlat" seçeneği vardır. Kaldırıcı sadece kendi başlangıç kaydını siler.
WebView2 Runtime yoksa (Windows 10'un eski kurulumları) indirme sayfasını önerir.

**Güncelleme**: uygulama açılışta ve 12 saatte bir GitHub'daki son sürüme bakar. Yeni sürüm varsa alt çubukta
"Güncelle" düğmesi çıkar; basınca kurulum dosyası indirilir, GitHub'ın verdiği SHA-256 özetiyle doğrulanır,
uygulama kapanıp sessizce güncellenir ve yeniden açılır. Kurulum dosyasıyla kurulmamış kopyada düğme sürüm
sayfasını açar. Yeni sürüm yayınlarken `LiveWall.csproj`'daki `Version` ile `installer\LiveWall.iss`'teki
`AppVersion` aynı olmalı, sürüm etiketi `v1.2.3` biçiminde ve kurulum dosyası sürüme ekli olmalı.

Üretmek için ([Inno Setup 6](https://jrsoftware.org/isinfo.php) gerekir):
```
dotnet publish LiveWall.csproj -c Release -r win-x64 --self-contained true -o publish
"%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe" installer\LiveWall.iss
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
- Arayüz ikonları: Lucide (github.com/lucide-icons/lucide, ISC lisansı).
