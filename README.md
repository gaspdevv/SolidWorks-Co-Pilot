# SolidWorks Co-Pilot

Co-Pilot, SolidWorks içinden ürün kartı hazırlamayı, teknik resim oluşturmayı ve parça veya montajı Odoo’ya yayımlamayı sağlar. Bu depo **2026.12.24.1** sürümünün Windows uzantılarını, Odoo 20 modülünü ve kurulum paketi hazırlama araçlarını içerir.

## Neler yapabilir?

- Ürün kartındaki bilgileri SolidWorks özel özelliklerine aktarır.
- Parça ve montajların teknik dosyalarını ortak bir klasöre toplar. Odoo’da aynı ürünün farklı PDF, DXF, STEP, STL, Parasolid, SolidWorks ve eDrawings dosyalarını birlikte listeler.
- Montaj ağacını ve bileşen miktarlarını Odoo ürün reçetelerine aktarır. Yayın penceresi içerik ve ekran yüksekliğine göre boyutlanır.
- A4 teknik resimlerde model ölçülerini, tanımlı tolerans sınırlarını ve imalat notlarını gösterir. Büyütülmüş Detay A için çizimi oluşturmadan önce bir kenar veya köşe seçin.
- CAD sohbetiyle desteklenen işlemleri önizleyip kullanıcı onayıyla uygular. Sohbet erişimi temel Co-Pilot paketindeki hesap bağlantısına bağlıdır.

## Windows kurulumu

1. SolidWorks 2020, 2023 veya 2026 için uygun paketi seçin. Hazır kurulum ZIP’iniz varsa doğrudan 3. adıma geçin.
2. Kaynaktan paket hazırlamak için Windows x64, PowerShell 7, .NET Framework 4.8, Mono.Cecil 0.11.6 ve sürümünüzle uyumlu yetkili Co-Pilot temel paketi gerekir. Temel paketin `dist/addin-v24` klasöründe ana eklenti, ürün kartı, Odoo uzantısı ve SolidWorks API DLL’leri bulunmalıdır. Kendi yatay A4 antetinizi kullanın. Temel DLL’ler ve özel antet bu depoya dahil değildir.

   ```powershell
   ./PaketHazirla.ps1 -SolidWorks 2020 -TemelPaket 'C:\Kurulum\Temel2020' -Antet 'C:\Kurulum\A4 Teknik Resim.DRWDOT' -CecilAssembly 'C:\Kurulum\Mono.Cecil.dll' -Hedef 'C:\Kurulum\CoPilot'
   ```

   Betik `SolidWorks2020` klasörünü ve bir ZIP oluşturur. Diğer sürümlerde yıl ve temel paket yolunu birlikte değiştirin.
3. ZIP’in tamamını kalıcı bir klasöre çıkarın. SolidWorks’ü kapatıp `KURULUM.cmd` dosyasını çalıştırın ve Windows yönetici onayını verin. Eklenti kayıtlı klasörden yüklenir. Kurulumdan sonra klasörü taşımayın.
4. SolidWorks’ü açın. **Araçlar → Eklentiler** bölümünde SolidWorks Co-Pilot’u etkinleştirin. Kaydedilmiş bir parçayla **Ürün Kartı** ve **Drive’a aktar** komutlarını kontrol edin.

## Odoo ve ortak klasör

Odoo 20 sunucusunda `odoo/pronom_copilot` klasörünü ek modül dizinine kopyalayın. Odoo’yu yeniden başlatıp uygulama listesini yenileyin ve **Pronom Co-Pilot Ürün Yayınlama** modülünü kurun. Mevcut kurulumlarda önce veritabanını ve dosya deposunu yedekleyin. Ürün formunda özel Teknik Dosyalar sekmesi varsa yeni görünümle çakışmadığını kontrol edin. Yayın yapacak kullanıcılara **Co-Pilot ürün yayınlama** grubunu verin.

Windows kullanıcı ortamında aşağıdaki değişkenleri kurulum öncesinde tanımlayın.

| Değişken | İçerik |
| --- | --- |
| `COPILOT_ODOO_URL` | Odoo ana adresi, örneğin `http://127.0.0.1:8069` |
| `COPILOT_ODOO_DB` | Veritabanı adı |
| `COPILOT_DRIVE_ROOT` | Ortak yayın klasörünün tam yolu |
| `COPILOT_PROJECTS_ROOT` | Ek teknik dosyaların aranacağı proje klasörü |
| `COPILOT_CHECKED_BY`, `COPILOT_APPROVED_BY` | Kontrol ve onay için varsayılan adlar |

Co-Pilot’ta **Odoo hesabı** üzerinden oturum açın. Son doğrulanan ad, bağlantı kesildiğinde de çizimin Çizen alanında kullanılır. Bir test parçasını Drive’a aktarın, ardından Odoo’da yayımlayın ve ürün kartındaki **Teknik dosyalar** sekmesini kontrol edin.
