BEGIN;

DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM reference."Reference" WHERE "Id" = 11079 AND "Name" <> 'Learning Mode') THEN
        RAISE EXCEPTION 'reference 11079 exists under another name; Learning Mode not added';
    END IF;
END $$;

INSERT INTO reference."Reference" ("Id", "Name", "Description", "CreatedDate", "CreatedByPersonId", "IsDeleted")
VALUES (11079, 'Learning Mode', 'Show what ingredients, techniques, tools and heats do on a recipe: on or off', now(), 1, false)
ON CONFLICT DO NOTHING;

INSERT INTO reference."ReferenceIndex" ("ReferenceId", "GroupId")
VALUES (11079, 6011)
ON CONFLICT DO NOTHING;

SELECT r."Id", r."Name", i."GroupId"
FROM reference."Reference" r
JOIN reference."ReferenceIndex" i ON i."ReferenceId" = r."Id"
WHERE r."Id" = 11079;

COMMIT;
