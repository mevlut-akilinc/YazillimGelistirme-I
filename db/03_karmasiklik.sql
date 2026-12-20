\encoding UTF8
\set ON_ERROR_STOP on
-- =====================================================================
-- 03_karmasiklik.sql — final: karmaşıklık analizi kolonları (VERİ SİLMEZ)
--
-- 01_schema.sql'i yeniden çalıştırmadan, mevcut bir veritabanına yeni kolonları ekler.
-- Birden fazla kez çalıştırılabilir (IF NOT EXISTS). Yeni kurulumda 01 + 02 yeterli, bu betiğe gerek yok.
--
--   psql -U sinav_app -d sinav_db -h localhost -f db/03_karmasiklik.sql
-- =====================================================================

BEGIN;

-- Soru: girdi şablonu ({n}, {dizi}…) ve denenecek n değerleri ("10000,20000,…")
ALTER TABLE questions    ADD COLUMN IF NOT EXISTS input_template   TEXT;
ALTER TABLE questions    ADD COLUMN IF NOT EXISTS complexity_sizes VARCHAR(200);

-- Kod sonucu: her n için süre/bellek ve uydurulan eğriler (rapor)
ALTER TABLE code_results ADD COLUMN IF NOT EXISTS analysis_detail  TEXT;

-- Demo verisindeki sıralama sorusu (02_seed.sql, soru 6): şablonu yoksa ekle
UPDATE questions
SET input_template = E'{n}\n{dizi}', complexity_sizes = '4000,8000,16000,32000,64000,128000,256000,512000,1024000'
WHERE type = 'Kodlama' AND input_template IS NULL
  AND body LIKE 'İlk satırda n, ikinci satırda n tam sayı veriliyor.%';

COMMIT;
