# ModVault

Windows oyunları için çevrimdışı mod yöneticisi. Modları ZIP arşivinden kurar, hangi modların aynı dosyayı değiştirdiğini gösterir ve istediğinizde özgün oyun dosyalarını geri koyar.

[English](README.md) · [Değişiklikler](CHANGELOG.md)

![Aynı dosyaları değiştiren iki mod, açık tema](docs/screenshots/modvault-light-tr.png)

## Neler yapar?

- **Özgün dosyaları saklar.** Bir mod oyun dosyasını değiştirmeden önce özgün dosya kopyalanır ve kopya SHA-256 ile denetlenir. *Özgün oyuna dön* hepsini geri koyar.
- **Ya hep ya hiç.** Her değişiklik, ilk dosyaya dokunulmadan önce kaydedilir. Dosya kilitliyse, disk dolarsa veya program yarıda kapanırsa yapılanlar geri alınır; en geç ModVault yeniden açıldığında.
- **Çakışmaları gösterir.** Aynı dosya birden çok modda varsa listede altta olan kazanır. Tek bir dosya için başka mod seçebilir, metin dosyalarını satır satır karşılaştırabilirsiniz.
- **Kuralları bilir.** Bir mod başka bir modu gerektirebilir (`Core Framework >=1.2.0`), ondan sonra yüklenebilir veya onunla çalışmıyor olarak işaretlenebilir. Liste bu kurallara göre sıralanabilir.
- **Elle yaptığınız değişikliği korur.** Uygulanmış bir mod dosyası sonradan değiştiyse, o hâli yenilenmeden önce kasada saklanır.
- **Güvensiz arşivi reddeder:** klasör dışına çıkan yollar, Windows aygıt adları, yinelenen adlar ve 4 GB'tan fazlasına açılan arşivler.
- **Modu değil profili paylaşır.** `.mvpack` dosyasında sıra, kurallar ve seçimler vardır; mod dosyası yoktur.
- Türkçe ve İngilizce, açık ve koyu tema. Hesap, izleme veya internet bağlantısı yok.

## Kurulum

1. [Sürümler sayfasından](https://github.com/zaferaltun05/mod-vault/releases) `ModVault-v1.1.0-win-x64-portable.zip` dosyasını indirip yazılabilir bir klasöre açın.
2. `ModVault.exe` dosyasını çalıştırın. Tarayıcınızda bir sayfa açılır. Bu sayfaya yalnızca sizin bilgisayarınızdan ve ModVault'un açtığı adresteki anahtarla ulaşılır.

64 bit Windows 10 veya 11 gerekir. .NET paketin içindedir. Program imzalı olmadığı için Windows SmartScreen uyarabilir; ZIP dosyasını `SHA256SUMS.txt` ile karşılaştırın.

Modlar ve yedekler programın yanındaki `vault` klasöründedir. Klasörün tamamı taşınabilir. Modlar uygulanmışken silmeyin: özgün oyun dosyalarınız oradadır.

## Sınırlar

Yalnızca `.zip` açar. `plugins.txt` gibi eklenti listelerini yönetmez, mod sitelerinden indirme yapmaz. Üretilmiş oyun klasörleriyle denendi, ticari bir oyunla denenmedi. Ayrıntı: [Bilinen sınırlar](docs/KNOWN_LIMITATIONS.md).

ModVault, insan yönlendirmesiyle yapay zekâ kodlama ajanları (Claude Code ve Antigravity) kullanılarak geliştirildi.

[MIT lisansı](LICENSE)
