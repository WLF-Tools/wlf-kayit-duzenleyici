# WLF Kayıt Düzenleyici

World League Football kariyer kaydında yabancı oyuncu kuralını kapatan küçük bir araç.

Kural kapanınca kariyerdeki tüm liglerde şunlar kalkar:

- yabancı oyuncu sınırı ve genç yabancı zorunluluğu
- kadro kayıt listesi sınırı, kulüpte ve ülkede yetişmiş oyuncu şartı
- Avrupa kupası listesi

Listede olmayan oyuncuları oyun, kayıt açılırken kendisi listeye geri alır. Kural yalnızca Klasik modda uygulandığı için araç World League modundaki kariyerlerde bir şey değiştirmez.

Araç Windows'un diline göre Türkçe ya da İngilizce açılır. Soru ekranında `L` yazarak dili değiştirebilirsin; seçim hatırlanır.

## Kullanım

1. Oyunu tamamen kapat. Oyun açıkken araç kayda dokunmaz.
2. `WLF-Kayit-Duzenleyici-x.y.z.exe` dosyasını çalıştır ve soruya `E` ile cevap ver.
3. Oyunu aç. Düzenlenmiş kariyer yüklenir.

Steam bulut kaydı için seçim isterse bu bilgisayardaki kaydı seç.

## Yedek ve geri alma

Araç yazmadan önce mevcut kaydı `%APPDATA%\World League Football\WLF-Yedekler\` klasörüne kopyalar. Eski hâline dönmek için oyunu kapatıp yedeği `career.wlf` adıyla `%APPDATA%\World League Football\cloud\` klasörüne kopyalaman yeterli.

## Nasıl çalışıyor

Oyun kariyeri kendi veritabanında tutar ve Steam Cloud için `cloud\career.wlf` adında bir kopyasını yazar. Açılışta bu kopya bildiğinden farklıysa onu yükler.

Araç en yeni kaydı okur, kariyerdeki `foreignRules` alanını `false` yapar ve `career.wlf` dosyasını oyunun biçimiyle (gzip, CRC-32 sağlama değeri, yeni kayıt saati) yeniden yazar. Kayıttaki başka hiçbir şey değişmez.

## Derleme

.NET 8 SDK gerekir.

```
dotnet publish WLFKayit.csproj -c Release -o out -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true
```

`v*` etiketi gönderildiğinde GitHub Actions exe'yi derleyip taslak bir release açar.

## English

A small tool that turns off the foreign player rule in a World League Football career save. With the rule off, every league in the career drops the foreign player limit, the squad registration list and the European cup list. Players left off the list are put back on it when the game loads the career. The rule only applies in Classic mode.

1. Close the game completely. The tool will not touch the save while the game is running.
2. Run `WLF-Kayit-Duzenleyici-x.y.z.exe` and answer `Y`. Type `L` at the prompt to switch between English and Turkish.
3. Start the game. The edited career loads.

The tool backs up the current save to `%APPDATA%\World League Football\WLF-Yedekler\` before writing. To undo, close the game and copy the backup into `%APPDATA%\World League Football\cloud\` as `career.wlf`. If Steam asks about the cloud save, choose the one on this computer.

## Lisans

MIT. Resmi bir araç değildir; World League Football ile bağlantısı yoktur. Kullanmadan önce kaydını yedeklemen önerilir.
