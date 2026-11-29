BEGIN;

UPDATE reference."Reference" SET "RestrictionKind" = 'allergy'
WHERE "RestrictionKind" IS NULL AND ("Id" BETWEEN 2012 AND 2018 OR "Id" BETWEEN 60700 AND 60736 OR "Id" IN (60747, 60748));

UPDATE reference."Reference" SET "RestrictionKind" = 'intolerance'
WHERE "RestrictionKind" IS NULL AND ("Id" IN (2002, 2019, 60749) OR "Id" BETWEEN 60737 AND 60746);

UPDATE reference."Reference" SET "RestrictionKind" = 'condition'
WHERE "RestrictionKind" IS NULL AND "Id" BETWEEN 60800 AND 60845;

UPDATE reference."Reference" SET "RestrictionKind" = 'diet'
WHERE "RestrictionKind" IS NULL AND ("Id" IN (2000, 2001) OR "Id" BETWEEN 2003 AND 2009 OR "Id" BETWEEN 60050 AND 60086);

UPDATE reference."Reference" SET "RestrictionKind" = 'practice'
WHERE "RestrictionKind" IS NULL AND ("Id" IN (2010, 2011) OR "Id" BETWEEN 60900 AND 60913);

UPDATE reference."Reference" SET "RestrictionKind" = 'preference'
WHERE "RestrictionKind" IS NULL AND "Id" BETWEEN 61000 AND 61024;

SELECT "RestrictionKind", count(*) AS types FROM reference."Reference"
WHERE "Id" BETWEEN 2000 AND 2019 OR "Id" BETWEEN 60050 AND 61024
GROUP BY "RestrictionKind" ORDER BY "RestrictionKind";

COMMIT;
