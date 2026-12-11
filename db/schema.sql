--
-- PostgreSQL database dump
--

\restrict zrzTvLEBHyks87WNV3hSlfsJ4Avqiy7qsdfUPCYDvFgIM36xDJq8rCc0gKyNlrD

-- Dumped from database version 16.15 (Debian 16.15-1.pgdg13+2)
-- Dumped by pg_dump version 16.15 (Ubuntu 16.15-0ubuntu0.24.04.1)

SET statement_timeout = 0;
SET lock_timeout = 0;
SET idle_in_transaction_session_timeout = 0;
SET client_encoding = 'UTF8';
SET standard_conforming_strings = on;
SELECT pg_catalog.set_config('search_path', '', false);
SET check_function_bodies = false;
SET xmloption = content;
SET client_min_messages = warning;
SET row_security = off;

--
-- Name: audit; Type: SCHEMA; Schema: -; Owner: -
--

CREATE SCHEMA audit;


--
-- Name: auth; Type: SCHEMA; Schema: -; Owner: -
--

CREATE SCHEMA auth;


--
-- Name: communication; Type: SCHEMA; Schema: -; Owner: -
--

CREATE SCHEMA communication;


--
-- Name: curation; Type: SCHEMA; Schema: -; Owner: -
--

CREATE SCHEMA curation;


--
-- Name: measurement; Type: SCHEMA; Schema: -; Owner: -
--

CREATE SCHEMA measurement;


--
-- Name: nutrient; Type: SCHEMA; Schema: -; Owner: -
--

CREATE SCHEMA nutrient;


--
-- Name: person; Type: SCHEMA; Schema: -; Owner: -
--

CREATE SCHEMA person;


--
-- Name: plan; Type: SCHEMA; Schema: -; Owner: -
--

CREATE SCHEMA plan;


--
-- Name: privacy; Type: SCHEMA; Schema: -; Owner: -
--

CREATE SCHEMA privacy;


--
-- Name: recipe; Type: SCHEMA; Schema: -; Owner: -
--

CREATE SCHEMA recipe;


--
-- Name: reference; Type: SCHEMA; Schema: -; Owner: -
--

CREATE SCHEMA reference;


--
-- Name: shopping; Type: SCHEMA; Schema: -; Owner: -
--

CREATE SCHEMA shopping;


--
-- Name: pg_trgm; Type: EXTENSION; Schema: -; Owner: -
--

CREATE EXTENSION IF NOT EXISTS pg_trgm WITH SCHEMA public;


--
-- Name: EXTENSION pg_trgm; Type: COMMENT; Schema: -; Owner: -
--

COMMENT ON EXTENSION pg_trgm IS 'text similarity measurement and index searching based on trigrams';


--
-- Name: DietGateAliasesWritten(); Type: FUNCTION; Schema: plan; Owner: -
--

CREATE FUNCTION plan."DietGateAliasesWritten"() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
BEGIN
    IF TG_OP = 'INSERT' THEN
        PERFORM plan."DietGateClearFoods"(ARRAY(SELECT n."IngredientId" FROM new_rows n));
    ELSIF TG_OP = 'DELETE' THEN
        PERFORM plan."DietGateClearFoods"(ARRAY(SELECT o."IngredientId" FROM old_rows o));
    ELSE
        PERFORM plan."DietGateClearFoods"(ARRAY(
            SELECT n."IngredientId" FROM new_rows n
            UNION
            SELECT o."IngredientId" FROM old_rows o));
    END IF;
    RETURN NULL;
END;
$$;


--
-- Name: DietGateClearFoods(bigint[]); Type: FUNCTION; Schema: plan; Owner: -
--

CREATE FUNCTION plan."DietGateClearFoods"(food_ids bigint[]) RETURNS void
    LANGUAGE plpgsql
    AS $$
DECLARE
    foods bigint[];
BEGIN
    IF food_ids IS NULL OR cardinality(food_ids) = 0 THEN
        RETURN;
    END IF;
    IF plan."DietGateDeferFoods"('nom.diet_gate_cleared', food_ids) THEN
        RETURN;
    END IF;
    foods := ARRAY(SELECT DISTINCT f FROM unnest(food_ids) f ORDER BY 1);
    DELETE FROM plan."DietFoodState" s
    WHERE s."BuildId" IN (SELECT b."Id" FROM plan."DietGateBuild" b)
      AND s."IngredientId" = ANY (foods);
    INSERT INTO plan."DietGateWrite" ("IngredientId") SELECT f FROM unnest(foods) f;
    INSERT INTO plan."DietGateWrite" ("RecipeId", "IngredientId")
    SELECT DISTINCT ri."RecipeId", ri."IngredientId" FROM recipe."RecipeIngredient" ri WHERE ri."IngredientId" = ANY (foods) ORDER BY 1, 2;
END;
$$;


--
-- Name: DietGateClearRecipes(bigint[]); Type: FUNCTION; Schema: plan; Owner: -
--

CREATE FUNCTION plan."DietGateClearRecipes"(recipe_ids bigint[]) RETURNS void
    LANGUAGE plpgsql
    AS $$
BEGIN
    IF recipe_ids IS NULL OR cardinality(recipe_ids) = 0 THEN
        RETURN;
    END IF;
    DELETE FROM plan."DietRecipeState" s
    WHERE s."BuildId" IN (SELECT b."Id" FROM plan."DietGateBuild" b)
      AND s."RecipeId" = ANY (ARRAY(SELECT DISTINCT r FROM unnest(recipe_ids) r ORDER BY 1));
    INSERT INTO plan."DietGateWrite" ("RecipeId")
    SELECT DISTINCT r FROM unnest(recipe_ids) r WHERE r IS NOT NULL ORDER BY 1;
END;
$$;


--
-- Name: DietGateCriteriaWritten(); Type: FUNCTION; Schema: plan; Owner: -
--

CREATE FUNCTION plan."DietGateCriteriaWritten"() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
BEGIN
    INSERT INTO plan."DietGateWrite" ("RecipeId", "IngredientId") VALUES (NULL, NULL);
    RETURN NULL;
END;
$$;


--
-- Name: DietGateDeferFoods(text, bigint[]); Type: FUNCTION; Schema: plan; Owner: -
--

CREATE FUNCTION plan."DietGateDeferFoods"(setting text, food_ids bigint[]) RETURNS boolean
    LANGUAGE plpgsql
    AS $$
BEGIN
    IF coalesce(current_setting('nom.diet_gate_foods', true), '') <> 'writer' THEN
        RETURN false;
    END IF;
    PERFORM set_config(setting, ARRAY(
        SELECT DISTINCT f FROM unnest(coalesce(food_ids, '{}') || coalesce(nullif(current_setting(setting, true), '')::bigint[], '{}')) f
        WHERE f IS NOT NULL ORDER BY 1)::text, true);
    RETURN true;
END;
$$;


--
-- Name: DietGateFeaturesWritten(); Type: FUNCTION; Schema: plan; Owner: -
--

CREATE FUNCTION plan."DietGateFeaturesWritten"() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
DECLARE
    moved boolean;
BEGIN
    IF TG_OP = 'INSERT' THEN
        moved := EXISTS (SELECT 1 FROM new_rows n WHERE n."Key" IN ('diet-second-reader-gate', 'diet-allergy-tier'));
    ELSIF TG_OP = 'DELETE' THEN
        moved := EXISTS (SELECT 1 FROM old_rows o WHERE o."Key" IN ('diet-second-reader-gate', 'diet-allergy-tier'));
    ELSE
        moved := EXISTS (SELECT 1 FROM new_rows n FULL JOIN old_rows o ON o."Id" = n."Id"
                         WHERE (n."Key" IN ('diet-second-reader-gate', 'diet-allergy-tier') OR o."Key" IN ('diet-second-reader-gate', 'diet-allergy-tier'))
                           AND (o."Key", o."IsEnabled", o."IsDeleted") IS DISTINCT FROM (n."Key", n."IsEnabled", n."IsDeleted"));
    END IF;
    IF moved THEN
        INSERT INTO plan."DietGateWrite" ("RecipeId", "IngredientId") VALUES (NULL, NULL);
    END IF;
    RETURN NULL;
END;
$$;


--
-- Name: DietGateFlushFoods(); Type: FUNCTION; Schema: plan; Owner: -
--

CREATE FUNCTION plan."DietGateFlushFoods"() RETURNS void
    LANGUAGE plpgsql
    AS $$
DECLARE
    cleared bigint[] := coalesce(nullif(current_setting('nom.diet_gate_cleared', true), '')::bigint[], '{}');
    held bigint[] := coalesce(nullif(current_setting('nom.diet_gate_held', true), '')::bigint[], '{}');
BEGIN
    PERFORM set_config('nom.diet_gate_foods', '', true);
    PERFORM set_config('nom.diet_gate_cleared', '', true);
    PERFORM set_config('nom.diet_gate_held', '', true);
    PERFORM plan."DietGateClearFoods"(cleared);
    IF cardinality(held) > 0 THEN
        PERFORM plan."DietGateHoldRecipes"(ARRAY(SELECT ri."RecipeId" FROM recipe."RecipeIngredient" ri WHERE ri."IngredientId" = ANY (held)));
    END IF;
END;
$$;


--
-- Name: DietGateFoodsWritten(); Type: FUNCTION; Schema: plan; Owner: -
--

CREATE FUNCTION plan."DietGateFoodsWritten"() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
BEGIN
    IF TG_OP = 'INSERT' THEN
        INSERT INTO plan."DietGateWrite" ("IngredientId") SELECT n."Id" FROM new_rows n ORDER BY 1;
    ELSIF TG_OP = 'DELETE' THEN
        PERFORM plan."DietGateClearFoods"(ARRAY(SELECT o."Id" FROM old_rows o));
    ELSE
        PERFORM plan."DietGateClearFoods"(ARRAY(
            SELECT n."Id" FROM new_rows n JOIN old_rows o ON o."Id" = n."Id"
            WHERE (o."Name", o."IsDeleted", o."FdcCategoryId", o."FdcDataType", o."FdcCategory", o."GramsPerMilliliter", o."GramsPerItem", o."ReferenceServingGrams", o."CurationStatusId")
                  IS DISTINCT FROM (n."Name", n."IsDeleted", n."FdcCategoryId", n."FdcDataType", n."FdcCategory", n."GramsPerMilliliter", n."GramsPerItem", n."ReferenceServingGrams", n."CurationStatusId")));
    END IF;
    RETURN NULL;
END;
$$;


--
-- Name: DietGateHoldRecipes(bigint[]); Type: FUNCTION; Schema: plan; Owner: -
--

CREATE FUNCTION plan."DietGateHoldRecipes"(recipe_ids bigint[]) RETURNS void
    LANGUAGE plpgsql
    AS $$
BEGIN
    IF recipe_ids IS NULL OR cardinality(recipe_ids) = 0 THEN
        RETURN;
    END IF;
    INSERT INTO plan."DietGateWrite" ("RecipeId")
    SELECT DISTINCT r FROM unnest(recipe_ids) r WHERE r IS NOT NULL ORDER BY 1;
END;
$$;


--
-- Name: DietGateJudgedHoldsWritten(); Type: FUNCTION; Schema: plan; Owner: -
--

CREATE FUNCTION plan."DietGateJudgedHoldsWritten"() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
BEGIN
    IF TG_OP = 'INSERT' THEN
        PERFORM plan."DietGateHoldRecipes"(ARRAY(SELECT n."RecipeId" FROM new_rows n));
    ELSIF TG_OP = 'DELETE' THEN
        PERFORM plan."DietGateHoldRecipes"(ARRAY(SELECT o."RecipeId" FROM old_rows o));
    ELSE
        PERFORM plan."DietGateHoldRecipes"(ARRAY(
            SELECT n."RecipeId" FROM new_rows n JOIN old_rows o ON o."Id" = n."Id"
            WHERE (o."RecipeId", o."RestrictionTypeId") IS DISTINCT FROM (n."RecipeId", n."RestrictionTypeId")
            UNION
            SELECT o."RecipeId" FROM new_rows n JOIN old_rows o ON o."Id" = n."Id"
            WHERE (o."RecipeId", o."RestrictionTypeId") IS DISTINCT FROM (n."RecipeId", n."RestrictionTypeId")));
    END IF;
    RETURN NULL;
END;
$$;


--
-- Name: DietGateLinesWritten(); Type: FUNCTION; Schema: plan; Owner: -
--

CREATE FUNCTION plan."DietGateLinesWritten"() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
BEGIN
    IF TG_OP = 'INSERT' THEN
        PERFORM plan."DietGateClearRecipes"(ARRAY(SELECT n."RecipeId" FROM new_rows n));
    ELSIF TG_OP = 'DELETE' THEN
        PERFORM plan."DietGateClearRecipes"(ARRAY(SELECT o."RecipeId" FROM old_rows o));
    ELSE
        PERFORM plan."DietGateClearRecipes"(ARRAY(
            SELECT n."RecipeId" FROM new_rows n
            WHERE NOT EXISTS (SELECT 1 FROM old_rows o
                              WHERE o."RecipeId" = n."RecipeId" AND o."IngredientId" = n."IngredientId" AND o."SortOrder" = n."SortOrder"
                                AND (o."RawLine", o."Quantity", o."MeasurementId", o."LineKind", o."AlcoholRetention", o."AlcoholRetentionBasis", o."IsDeleted")
                                    IS NOT DISTINCT FROM (n."RawLine", n."Quantity", n."MeasurementId", n."LineKind", n."AlcoholRetention", n."AlcoholRetentionBasis", n."IsDeleted"))
            UNION
            SELECT o."RecipeId" FROM old_rows o
            WHERE NOT EXISTS (SELECT 1 FROM new_rows n
                              WHERE n."RecipeId" = o."RecipeId" AND n."IngredientId" = o."IngredientId" AND n."SortOrder" = o."SortOrder")));
    END IF;
    RETURN NULL;
END;
$$;


--
-- Name: DietGateNutrientsWritten(); Type: FUNCTION; Schema: plan; Owner: -
--

CREATE FUNCTION plan."DietGateNutrientsWritten"() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
BEGIN
    IF TG_OP = 'INSERT' THEN
        PERFORM plan."DietGateClearFoods"(ARRAY(
            SELECT n."IngredientId" FROM new_rows n
            WHERE n."NutrientId" IN (SELECT c."NutrientId" FROM plan."RestrictionCriterion" c WHERE c."NutrientId" IS NOT NULL)));
    ELSIF TG_OP = 'DELETE' THEN
        PERFORM plan."DietGateClearFoods"(ARRAY(
            SELECT o."IngredientId" FROM old_rows o
            WHERE o."NutrientId" IN (SELECT c."NutrientId" FROM plan."RestrictionCriterion" c WHERE c."NutrientId" IS NOT NULL)));
    ELSE
        PERFORM plan."DietGateClearFoods"(ARRAY(
            SELECT x."IngredientId" FROM new_rows n JOIN old_rows o ON o."Id" = n."Id"
                CROSS JOIN LATERAL (VALUES (o."IngredientId", o."NutrientId"), (n."IngredientId", n."NutrientId")) x("IngredientId", "NutrientId")
            WHERE (o."IngredientId", o."NutrientId", o."Amount", o."IsDeleted") IS DISTINCT FROM (n."IngredientId", n."NutrientId", n."Amount", n."IsDeleted")
              AND x."NutrientId" IN (SELECT c."NutrientId" FROM plan."RestrictionCriterion" c WHERE c."NutrientId" IS NOT NULL)));
    END IF;
    RETURN NULL;
END;
$$;


--
-- Name: DietGateProposalsWritten(); Type: FUNCTION; Schema: plan; Owner: -
--

CREATE FUNCTION plan."DietGateProposalsWritten"() RETURNS trigger
    LANGUAGE plpgsql
    AS $_$
DECLARE
    picked text[];
BEGIN
    IF TG_OP = 'INSERT' THEN
        picked := ARRAY(SELECT n."ProposedValue" FROM new_rows n
                        WHERE n."Field" = 'fdc_link' AND n."Status" = 4 AND n."Source" LIKE 'ai:%' AND NOT n."IsDeleted");
    ELSIF TG_OP = 'DELETE' THEN
        picked := ARRAY(SELECT o."ProposedValue" FROM old_rows o
                        WHERE o."Field" = 'fdc_link' AND o."Status" = 4 AND o."Source" LIKE 'ai:%' AND NOT o."IsDeleted");
    ELSE
        picked := ARRAY(
            SELECT x."ProposedValue" FROM new_rows n JOIN old_rows o ON o."Id" = n."Id"
                CROSS JOIN LATERAL (VALUES (o."ProposedValue"), (n."ProposedValue")) x("ProposedValue")
            WHERE ((o."Field" = 'fdc_link' AND o."Status" = 4 AND o."Source" LIKE 'ai:%' AND NOT o."IsDeleted")
                   OR (n."Field" = 'fdc_link' AND n."Status" = 4 AND n."Source" LIKE 'ai:%' AND NOT n."IsDeleted"))
              AND (o."Field", o."Status", o."Source", o."CurrentValue", o."ProposedValue", o."IsDeleted")
                  IS DISTINCT FROM (n."Field", n."Status", n."Source", n."CurrentValue", n."ProposedValue", n."IsDeleted"));
    END IF;
    IF cardinality(picked) = 0 THEN
        RETURN NULL;
    END IF;
    IF plan."DietGateDeferFoods"('nom.diet_gate_held', ARRAY(SELECT DISTINCT v::bigint FROM unnest(picked) v WHERE v ~ '^[0-9]{1,18}$')) THEN
        RETURN NULL;
    END IF;
    PERFORM plan."DietGateHoldRecipes"(ARRAY(
        SELECT ri."RecipeId" FROM recipe."RecipeIngredient" ri
        WHERE ri."IngredientId" = ANY (ARRAY(SELECT DISTINCT v::bigint FROM unnest(picked) v WHERE v ~ '^[0-9]{1,18}$'))));
    RETURN NULL;
END;
$_$;


--
-- Name: DietGateReadingsWritten(); Type: FUNCTION; Schema: plan; Owner: -
--

CREATE FUNCTION plan."DietGateReadingsWritten"() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM auth."PlatformFeature" f
                   WHERE f."Key" IN ('diet-second-reader-gate', 'diet-allergy-tier') AND f."IsEnabled" AND NOT f."IsDeleted") THEN
        RETURN NULL;
    END IF;
    IF TG_OP = 'INSERT' THEN
        PERFORM plan."DietGateHoldRecipes"(ARRAY(SELECT n."RecipeId" FROM new_rows n));
    ELSIF TG_OP = 'DELETE' THEN
        PERFORM plan."DietGateHoldRecipes"(ARRAY(SELECT o."RecipeId" FROM old_rows o));
    ELSE
        PERFORM plan."DietGateHoldRecipes"(ARRAY(
            SELECT n."RecipeId" FROM new_rows n JOIN old_rows o ON o."RecipeId" = n."RecipeId" AND o."Model" = n."Model"
            WHERE (o."PromptSignature", o."TextSignature", o."Readable", o."Verdicts")
                  IS DISTINCT FROM (n."PromptSignature", n."TextSignature", n."Readable", n."Verdicts")
            UNION
            SELECT n."RecipeId" FROM new_rows n
            WHERE NOT EXISTS (SELECT 1 FROM old_rows o WHERE o."RecipeId" = n."RecipeId" AND o."Model" = n."Model")
            UNION
            SELECT o."RecipeId" FROM old_rows o
            WHERE NOT EXISTS (SELECT 1 FROM new_rows n WHERE n."RecipeId" = o."RecipeId" AND n."Model" = o."Model")));
    END IF;
    RETURN NULL;
END;
$$;


--
-- Name: DietGateRecipesWritten(); Type: FUNCTION; Schema: plan; Owner: -
--

CREATE FUNCTION plan."DietGateRecipesWritten"() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
BEGIN
    PERFORM plan."DietGateClearRecipes"(ARRAY(
        SELECT n."Id" FROM new_rows n JOIN old_rows o ON o."Id" = n."Id"
        WHERE (o."Servings", o."RecipeServings", o."IsDeleted", o."Name", o."SourceUrl", o."ScrapedAtUtc", o."SourceAttribution")
            IS DISTINCT FROM (n."Servings", n."RecipeServings", n."IsDeleted", n."Name", n."SourceUrl", n."ScrapedAtUtc", n."SourceAttribution")));
    RETURN NULL;
END;
$$;


--
-- Name: DietGateStatementsWritten(); Type: FUNCTION; Schema: plan; Owner: -
--

CREATE FUNCTION plan."DietGateStatementsWritten"() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
BEGIN
    IF TG_OP = 'INSERT' THEN
        PERFORM plan."DietGateClearFoods"(ARRAY(SELECT n."IngredientId" FROM new_rows n WHERE n."HouseholdId" IS NULL));
    ELSIF TG_OP = 'DELETE' THEN
        PERFORM plan."DietGateClearFoods"(ARRAY(SELECT o."IngredientId" FROM old_rows o WHERE o."HouseholdId" IS NULL));
    ELSE
        PERFORM plan."DietGateClearFoods"(ARRAY(
            SELECT n."IngredientId" FROM new_rows n WHERE n."HouseholdId" IS NULL
            UNION
            SELECT o."IngredientId" FROM old_rows o WHERE o."HouseholdId" IS NULL));
    END IF;
    RETURN NULL;
END;
$$;


--
-- Name: DietGateStepsWritten(); Type: FUNCTION; Schema: plan; Owner: -
--

CREATE FUNCTION plan."DietGateStepsWritten"() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
DECLARE
    wide boolean := EXISTS (SELECT 1 FROM auth."PlatformFeature" f
                            WHERE f."Key" IN ('diet-second-reader-gate', 'diet-allergy-tier') AND f."IsEnabled" AND NOT f."IsDeleted");
BEGIN
    IF TG_OP = 'INSERT' THEN
        PERFORM plan."DietGateClearRecipes"(ARRAY(
            SELECT DISTINCT n."RecipeId" FROM new_rows n JOIN recipe."Recipe" r ON r."Id" = n."RecipeId" WHERE wide OR r."ScrapedAtUtc" IS NOT NULL));
    ELSIF TG_OP = 'DELETE' THEN
        PERFORM plan."DietGateClearRecipes"(ARRAY(
            SELECT DISTINCT o."RecipeId" FROM old_rows o JOIN recipe."Recipe" r ON r."Id" = o."RecipeId" WHERE wide OR r."ScrapedAtUtc" IS NOT NULL));
    ELSE
        PERFORM plan."DietGateClearRecipes"(ARRAY(
            SELECT DISTINCT x."RecipeId" FROM (
                SELECT n."RecipeId" FROM new_rows n
                WHERE NOT EXISTS (SELECT 1 FROM old_rows o
                                  WHERE o."RecipeId" = n."RecipeId" AND o."StepNumber" = n."StepNumber"
                                    AND (o."Description", o."IsDeleted") IS NOT DISTINCT FROM (n."Description", n."IsDeleted"))
                UNION
                SELECT o."RecipeId" FROM old_rows o
                WHERE NOT EXISTS (SELECT 1 FROM new_rows n WHERE n."RecipeId" = o."RecipeId" AND n."StepNumber" = o."StepNumber")) x
            JOIN recipe."Recipe" r ON r."Id" = x."RecipeId" WHERE wide OR r."ScrapedAtUtc" IS NOT NULL));
    END IF;
    RETURN NULL;
END;
$$;


--
-- Name: DietGateThirdReadingsWritten(); Type: FUNCTION; Schema: plan; Owner: -
--

CREATE FUNCTION plan."DietGateThirdReadingsWritten"() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM auth."PlatformFeature" f
                   WHERE f."Key" = 'diet-allergy-tier' AND f."IsEnabled" AND NOT f."IsDeleted") THEN
        RETURN NULL;
    END IF;
    IF TG_OP = 'INSERT' THEN
        PERFORM plan."DietGateHoldRecipes"(ARRAY(SELECT n."RecipeId" FROM new_rows n));
    ELSIF TG_OP = 'DELETE' THEN
        PERFORM plan."DietGateHoldRecipes"(ARRAY(SELECT o."RecipeId" FROM old_rows o));
    ELSE
        PERFORM plan."DietGateHoldRecipes"(ARRAY(
            SELECT n."RecipeId" FROM new_rows n JOIN old_rows o ON o."Id" = n."Id"
            WHERE (o."RecipeId", o."RestrictionTypeId", o."TextSignature", o."Clear") IS DISTINCT FROM (n."RecipeId", n."RestrictionTypeId", n."TextSignature", n."Clear")
            UNION
            SELECT o."RecipeId" FROM new_rows n JOIN old_rows o ON o."Id" = n."Id"
            WHERE (o."RecipeId", o."RestrictionTypeId", o."TextSignature", o."Clear") IS DISTINCT FROM (n."RecipeId", n."RestrictionTypeId", n."TextSignature", n."Clear")));
    END IF;
    RETURN NULL;
END;
$$;


--
-- Name: DietGateUnitsWritten(); Type: FUNCTION; Schema: plan; Owner: -
--

CREATE FUNCTION plan."DietGateUnitsWritten"() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
BEGIN
    IF TG_OP = 'DELETE' THEN
        PERFORM plan."DietGateClearRecipes"(ARRAY(
            SELECT DISTINCT ri."RecipeId" FROM recipe."RecipeIngredient" ri
            WHERE ri."MeasurementId" IN (SELECT o."Id" FROM old_rows o)));
    ELSE
        PERFORM plan."DietGateClearRecipes"(ARRAY(
            SELECT DISTINCT ri."RecipeId" FROM recipe."RecipeIngredient" ri
            WHERE ri."MeasurementId" IN (
                SELECT n."Id" FROM new_rows n JOIN old_rows o ON o."Id" = n."Id"
                WHERE (o."MeasurementCategoryId", o."BaseUnitConversionFactor", o."IsContainer", o."IsDeleted")
                      IS DISTINCT FROM (n."MeasurementCategoryId", n."BaseUnitConversionFactor", n."IsContainer", n."IsDeleted"))));
    END IF;
    RETURN NULL;
END;
$$;


--
-- Name: DietGateWordingsWritten(); Type: FUNCTION; Schema: plan; Owner: -
--

CREATE FUNCTION plan."DietGateWordingsWritten"() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
DECLARE
    wordings text[];
    foods bigint[];
BEGIN
    IF TG_OP = 'INSERT' THEN
        wordings := ARRAY(SELECT DISTINCT lower(n."Wording") FROM new_rows n WHERE n."Verdict" = 'category' AND NOT n."IsDeleted");
        foods := ARRAY(SELECT DISTINCT n."IngredientId" FROM new_rows n WHERE n."Verdict" = 'food' AND n."IngredientId" IS NOT NULL AND NOT n."IsDeleted");
    ELSIF TG_OP = 'DELETE' THEN
        wordings := ARRAY(SELECT DISTINCT lower(o."Wording") FROM old_rows o WHERE o."Verdict" = 'category' AND NOT o."IsDeleted");
        foods := ARRAY(SELECT DISTINCT o."IngredientId" FROM old_rows o WHERE o."Verdict" = 'food' AND o."IngredientId" IS NOT NULL AND NOT o."IsDeleted");
    ELSE
        wordings := ARRAY(
            SELECT DISTINCT lower(x."Wording") FROM new_rows n JOIN old_rows o ON o."Id" = n."Id"
                CROSS JOIN LATERAL (VALUES (o."Wording", o."Verdict", o."IsDeleted"), (n."Wording", n."Verdict", n."IsDeleted")) x("Wording", "Verdict", "IsDeleted")
            WHERE x."Verdict" = 'category' AND NOT x."IsDeleted"
              AND (o."Wording", o."Verdict", o."IngredientId", o."FdcCategoryId", o."CategoryHead", o."IsDeleted")
                  IS DISTINCT FROM (n."Wording", n."Verdict", n."IngredientId", n."FdcCategoryId", n."CategoryHead", n."IsDeleted"));
        foods := ARRAY(
            SELECT DISTINCT x."IngredientId" FROM new_rows n JOIN old_rows o ON o."Id" = n."Id"
                CROSS JOIN LATERAL (VALUES (o."IngredientId", o."Verdict", o."IsDeleted"), (n."IngredientId", n."Verdict", n."IsDeleted")) x("IngredientId", "Verdict", "IsDeleted")
            WHERE x."Verdict" = 'food' AND x."IngredientId" IS NOT NULL AND NOT x."IsDeleted"
              AND (o."Wording", o."Verdict", o."IngredientId", o."FdcCategoryId", o."CategoryHead", o."IsDeleted")
                  IS DISTINCT FROM (n."Wording", n."Verdict", n."IngredientId", n."FdcCategoryId", n."CategoryHead", n."IsDeleted"));
    END IF;
    IF coalesce(current_setting('nom.diet_wording_holds', true), '') = 'writer' THEN
        foods := '{}';
    ELSE
        foods := ARRAY(
            SELECT f FROM unnest(foods) f
            WHERE EXISTS (SELECT 1 FROM curation."FoodCatalogProposal" p
                          WHERE p."ProposedValue" = f::text AND p."Field" = 'fdc_link' AND p."Status" = 4 AND p."Source" LIKE 'ai:%' AND NOT p."IsDeleted"));
    END IF;
    IF cardinality(foods) > 0 AND plan."DietGateDeferFoods"('nom.diet_gate_held', foods) THEN
        foods := '{}';
    END IF;
    IF cardinality(wordings) = 0 AND cardinality(foods) = 0 THEN
        RETURN NULL;
    END IF;
    PERFORM plan."DietGateHoldRecipes"(ARRAY(
        SELECT ri."RecipeId" FROM unnest(wordings) w("Wording")
            JOIN recipe."Ingredient" i ON i."Name" ILIKE replace(replace(replace(w."Wording", '\', '\\'), '%', '\%'), '_', '\_') AND lower(i."Name") = w."Wording"
            JOIN recipe."RecipeIngredient" ri ON ri."IngredientId" = i."Id"
        UNION
        SELECT ri."RecipeId" FROM recipe."RecipeIngredient" ri WHERE ri."IngredientId" = ANY (foods)));
    RETURN NULL;
END;
$$;


SET default_tablespace = '';

SET default_table_access_method = heap;

--
-- Name: AuditLogEntry; Type: TABLE; Schema: audit; Owner: -
--

CREATE TABLE audit."AuditLogEntry" (
    "Id" bigint NOT NULL,
    "EntityType" character varying(256) NOT NULL,
    "EntityId" bigint NOT NULL,
    "ChangeType" character varying(50) NOT NULL,
    "PropertyName" character varying(256),
    "OldValue" character varying(4000),
    "NewValue" character varying(4000),
    "Timestamp" timestamp with time zone NOT NULL,
    "ChangedByPersonId" bigint NOT NULL
);


--
-- Name: AuditLogEntry_Id_seq; Type: SEQUENCE; Schema: audit; Owner: -
--

ALTER TABLE audit."AuditLogEntry" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME audit."AuditLogEntry_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: AspNetRoleClaims; Type: TABLE; Schema: auth; Owner: -
--

CREATE TABLE auth."AspNetRoleClaims" (
    "Id" integer NOT NULL,
    "RoleId" text NOT NULL,
    "ClaimType" text,
    "ClaimValue" text
);


--
-- Name: AspNetRoleClaims_Id_seq; Type: SEQUENCE; Schema: auth; Owner: -
--

ALTER TABLE auth."AspNetRoleClaims" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME auth."AspNetRoleClaims_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: AspNetRoles; Type: TABLE; Schema: auth; Owner: -
--

CREATE TABLE auth."AspNetRoles" (
    "Id" text NOT NULL,
    "Name" character varying(256),
    "NormalizedName" character varying(256),
    "ConcurrencyStamp" text
);


--
-- Name: AspNetUserClaims; Type: TABLE; Schema: auth; Owner: -
--

CREATE TABLE auth."AspNetUserClaims" (
    "Id" integer NOT NULL,
    "UserId" text NOT NULL,
    "ClaimType" text,
    "ClaimValue" text
);


--
-- Name: AspNetUserClaims_Id_seq; Type: SEQUENCE; Schema: auth; Owner: -
--

ALTER TABLE auth."AspNetUserClaims" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME auth."AspNetUserClaims_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: AspNetUserLogins; Type: TABLE; Schema: auth; Owner: -
--

CREATE TABLE auth."AspNetUserLogins" (
    "LoginProvider" text NOT NULL,
    "ProviderKey" text NOT NULL,
    "ProviderDisplayName" text,
    "UserId" text NOT NULL
);


--
-- Name: AspNetUserRoles; Type: TABLE; Schema: auth; Owner: -
--

CREATE TABLE auth."AspNetUserRoles" (
    "UserId" text NOT NULL,
    "RoleId" text NOT NULL
);


--
-- Name: AspNetUserTokens; Type: TABLE; Schema: auth; Owner: -
--

CREATE TABLE auth."AspNetUserTokens" (
    "UserId" text NOT NULL,
    "LoginProvider" text NOT NULL,
    "Name" text NOT NULL,
    "Value" text
);


--
-- Name: AspNetUsers; Type: TABLE; Schema: auth; Owner: -
--

CREATE TABLE auth."AspNetUsers" (
    "Id" text NOT NULL,
    "UserName" character varying(256),
    "NormalizedUserName" character varying(256),
    "Email" character varying(256),
    "NormalizedEmail" character varying(256),
    "EmailConfirmed" boolean NOT NULL,
    "PasswordHash" text,
    "SecurityStamp" text,
    "ConcurrencyStamp" text,
    "PhoneNumber" text,
    "PhoneNumberConfirmed" boolean NOT NULL,
    "TwoFactorEnabled" boolean NOT NULL,
    "LockoutEnd" timestamp with time zone,
    "LockoutEnabled" boolean NOT NULL,
    "AccessFailedCount" integer NOT NULL
);


--
-- Name: DataProtectionKeys; Type: TABLE; Schema: auth; Owner: -
--

CREATE TABLE auth."DataProtectionKeys" (
    "Id" integer NOT NULL,
    "FriendlyName" text,
    "Xml" text
);


--
-- Name: DataProtectionKeys_Id_seq; Type: SEQUENCE; Schema: auth; Owner: -
--

ALTER TABLE auth."DataProtectionKeys" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME auth."DataProtectionKeys_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: HouseholdEntityPersonEntity; Type: TABLE; Schema: auth; Owner: -
--

CREATE TABLE auth."HouseholdEntityPersonEntity" (
    "HouseholdEntityId" bigint NOT NULL,
    "MembersId" bigint NOT NULL
);


--
-- Name: HouseholdEntityRecipeEntity; Type: TABLE; Schema: auth; Owner: -
--

CREATE TABLE auth."HouseholdEntityRecipeEntity" (
    "HouseholdEntityId" bigint NOT NULL,
    "MadeRecipesId" bigint NOT NULL
);


--
-- Name: OpenIddictApplications; Type: TABLE; Schema: auth; Owner: -
--

CREATE TABLE auth."OpenIddictApplications" (
    "Id" text NOT NULL,
    "ApplicationType" character varying(50),
    "ClientId" character varying(100),
    "ClientSecret" text,
    "ClientType" character varying(50),
    "ConcurrencyToken" character varying(50),
    "ConsentType" character varying(50),
    "DisplayName" text,
    "DisplayNames" text,
    "JsonWebKeySet" text,
    "Permissions" text,
    "PostLogoutRedirectUris" text,
    "Properties" text,
    "RedirectUris" text,
    "Requirements" text,
    "Settings" text
);


--
-- Name: OpenIddictAuthorizations; Type: TABLE; Schema: auth; Owner: -
--

CREATE TABLE auth."OpenIddictAuthorizations" (
    "Id" text NOT NULL,
    "ApplicationId" text,
    "ConcurrencyToken" character varying(50),
    "CreationDate" timestamp with time zone,
    "Properties" text,
    "Scopes" text,
    "Status" character varying(50),
    "Subject" character varying(400),
    "Type" character varying(50)
);


--
-- Name: OpenIddictScopes; Type: TABLE; Schema: auth; Owner: -
--

CREATE TABLE auth."OpenIddictScopes" (
    "Id" text NOT NULL,
    "ConcurrencyToken" character varying(50),
    "Description" text,
    "Descriptions" text,
    "DisplayName" text,
    "DisplayNames" text,
    "Name" character varying(200),
    "Properties" text,
    "Resources" text
);


--
-- Name: OpenIddictTokens; Type: TABLE; Schema: auth; Owner: -
--

CREATE TABLE auth."OpenIddictTokens" (
    "Id" text NOT NULL,
    "ApplicationId" text,
    "AuthorizationId" text,
    "ConcurrencyToken" character varying(50),
    "CreationDate" timestamp with time zone,
    "ExpirationDate" timestamp with time zone,
    "Payload" text,
    "Properties" text,
    "RedemptionDate" timestamp with time zone,
    "ReferenceId" character varying(100),
    "Status" character varying(50),
    "Subject" character varying(400),
    "Type" character varying(150)
);


--
-- Name: PlatformFeature; Type: TABLE; Schema: auth; Owner: -
--

CREATE TABLE auth."PlatformFeature" (
    "Id" bigint NOT NULL,
    "Key" character varying(100) NOT NULL,
    "IsEnabled" boolean DEFAULT false NOT NULL,
    "Description" character varying(500),
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: PlatformFeature_Id_seq; Type: SEQUENCE; Schema: auth; Owner: -
--

ALTER TABLE auth."PlatformFeature" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME auth."PlatformFeature_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: Message; Type: TABLE; Schema: communication; Owner: -
--

CREATE TABLE communication."Message" (
    "Id" bigint NOT NULL,
    "MessageThreadId" bigint NOT NULL,
    "SenderPersonId" bigint NOT NULL,
    "Content" text NOT NULL,
    "Timestamp" timestamp with time zone NOT NULL,
    "IsRead" boolean NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: MessageThread; Type: TABLE; Schema: communication; Owner: -
--

CREATE TABLE communication."MessageThread" (
    "Id" bigint NOT NULL,
    "ThreadType" integer NOT NULL,
    "RecipeId" bigint,
    "IngredientId" bigint,
    "PlanId" bigint,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: MessageThreadParticipant; Type: TABLE; Schema: communication; Owner: -
--

CREATE TABLE communication."MessageThreadParticipant" (
    "MessageThreadId" bigint NOT NULL,
    "PersonId" bigint NOT NULL,
    "DateJoined" timestamp with time zone NOT NULL,
    "IsArchived" boolean NOT NULL,
    "IsPinned" boolean NOT NULL,
    "Id" bigint DEFAULT 0 NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: MessageThread_Id_seq; Type: SEQUENCE; Schema: communication; Owner: -
--

ALTER TABLE communication."MessageThread" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME communication."MessageThread_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: Message_Id_seq; Type: SEQUENCE; Schema: communication; Owner: -
--

ALTER TABLE communication."Message" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME communication."Message_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: CurationFeedback; Type: TABLE; Schema: curation; Owner: -
--

CREATE TABLE curation."CurationFeedback" (
    "Id" bigint NOT NULL,
    "EntityId" bigint NOT NULL,
    "EntityTypeId" bigint NOT NULL,
    "AdminId" bigint NOT NULL,
    "FeedbackNotes" text NOT NULL,
    "FeedbackTypeId" bigint NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: CurationFeedback_Id_seq; Type: SEQUENCE; Schema: curation; Owner: -
--

ALTER TABLE curation."CurationFeedback" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME curation."CurationFeedback_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: FoodCatalogProposal; Type: TABLE; Schema: curation; Owner: -
--

CREATE TABLE curation."FoodCatalogProposal" (
    "Id" bigint NOT NULL,
    "Action" integer NOT NULL,
    "IngredientId" bigint,
    "FdcId" character varying(255),
    "Field" character varying(64),
    "CurrentValue" character varying(2047),
    "ProposedValue" character varying(2047),
    "Confidence" numeric(4,3),
    "Reason" character varying(2047),
    "Source" character varying(255) NOT NULL,
    "Batch" character varying(128),
    "Status" integer NOT NULL,
    "ReviewedByPersonId" bigint,
    "ReviewedAt" timestamp with time zone,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: FoodCatalogProposal_Id_seq; Type: SEQUENCE; Schema: curation; Owner: -
--

ALTER TABLE curation."FoodCatalogProposal" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME curation."FoodCatalogProposal_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: LaneDecision; Type: TABLE; Schema: curation; Owner: -
--

CREATE TABLE curation."LaneDecision" (
    "Id" bigint NOT NULL,
    "Lane" character varying(64) NOT NULL,
    "Tier" character varying(64) NOT NULL,
    "Subject" character varying(255) NOT NULL,
    "Decision" character varying(255),
    "Mode" character varying(16) NOT NULL,
    "Written" boolean NOT NULL,
    "Writes" boolean NOT NULL,
    "SignatureHash" character varying(128),
    "Stratum" character varying(128),
    "SignalsJson" jsonb,
    "VerdictsJson" jsonb,
    "AuditOutcome" character varying(16),
    "AuditJson" jsonb,
    "AuditedAt" timestamp with time zone,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: LaneDecision_Id_seq; Type: SEQUENCE; Schema: curation; Owner: -
--

ALTER TABLE curation."LaneDecision" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME curation."LaneDecision_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: LaneState; Type: TABLE; Schema: curation; Owner: -
--

CREATE TABLE curation."LaneState" (
    "Id" bigint NOT NULL,
    "Lane" character varying(64) NOT NULL,
    "Tier" character varying(64) NOT NULL,
    "Mode" character varying(16) NOT NULL,
    "SignatureHash" character varying(128),
    "PausedSignatureHash" character varying(128),
    "FiguresJson" jsonb,
    "Reason" character varying(1023),
    "Since" timestamp with time zone NOT NULL,
    "WindowStart" timestamp with time zone NOT NULL,
    "LastCleanAt" timestamp with time zone,
    "EvaluatedAt" timestamp with time zone,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: LaneState_Id_seq; Type: SEQUENCE; Schema: curation; Owner: -
--

ALTER TABLE curation."LaneState" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME curation."LaneState_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: Measurement; Type: TABLE; Schema: measurement; Owner: -
--

CREATE TABLE measurement."Measurement" (
    "Id" bigint NOT NULL,
    "Name" character varying(100) NOT NULL,
    "Description" character varying(500),
    "Symbol" character varying(20) NOT NULL,
    "MeasurementCategoryId" bigint NOT NULL,
    "IsBaseUnit" boolean NOT NULL,
    "BaseUnitConversionFactor" numeric(18,6),
    "IsContainer" boolean DEFAULT false NOT NULL,
    "MeasurementType" character varying(21) NOT NULL,
    "IngredientId" bigint,
    "TypicalQuantity" numeric(18,4),
    "IsPreferredUnit" boolean,
    "PreferredMeasurementId" bigint,
    "DefaultMeasurementId" bigint,
    "IsPreferred" boolean,
    "Notes" character varying(500),
    "NutrientId" bigint,
    "StandardAmount" numeric(18,4),
    "IsStandardUnit" boolean,
    "StandardMeasurementId" bigint,
    "NutrientMeasurementEntity_DefaultMeasurementId" bigint,
    "StandardDailyValue" numeric,
    "StandardDailyValueUnit" character varying(50),
    "NutrientMeasurementEntity_Notes" character varying(500),
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: MeasurementCategory; Type: TABLE; Schema: measurement; Owner: -
--

CREATE TABLE measurement."MeasurementCategory" (
    "Id" bigint NOT NULL,
    "Name" character varying(100) NOT NULL,
    "Description" character varying(500),
    "BaseUnitId" bigint,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: MeasurementCategory_Id_seq; Type: SEQUENCE; Schema: measurement; Owner: -
--

ALTER TABLE measurement."MeasurementCategory" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME measurement."MeasurementCategory_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: MeasurementConversion; Type: TABLE; Schema: measurement; Owner: -
--

CREATE TABLE measurement."MeasurementConversion" (
    "Id" bigint NOT NULL,
    "FromMeasurementId" bigint NOT NULL,
    "ToMeasurementId" bigint NOT NULL,
    "ConversionFactor" numeric(18,6) NOT NULL,
    "Offset" numeric(18,6),
    "Formula" character varying(100),
    "IsDirectConversion" boolean NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: MeasurementConversion_Id_seq; Type: SEQUENCE; Schema: measurement; Owner: -
--

ALTER TABLE measurement."MeasurementConversion" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME measurement."MeasurementConversion_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: Measurement_Id_seq; Type: SEQUENCE; Schema: measurement; Owner: -
--

ALTER TABLE measurement."Measurement" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME measurement."Measurement_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: IngredientContainerSize; Type: TABLE; Schema: nutrient; Owner: -
--

CREATE TABLE nutrient."IngredientContainerSize" (
    "Id" bigint NOT NULL,
    "IngredientId" bigint NOT NULL,
    "ContainerKind" character varying(16) NOT NULL,
    "Era" character varying(16) NOT NULL,
    "SourceAttribution" character varying(1023),
    "Evidence" character varying(1023),
    "SizeWord" character varying(16) NOT NULL,
    "NetGrams" numeric(10,2) NOT NULL,
    "DrainedGrams" numeric(10,2),
    "SizeText" character varying(255) NOT NULL,
    "SourceRef" character varying(255) NOT NULL,
    "Class" character varying(64) NOT NULL,
    "SourcesAgreeing" integer NOT NULL,
    "ModeShare" numeric(5,4),
    "Products" integer,
    "HoldoutAgree" integer,
    "HoldoutLines" integer,
    "Status" character varying(16) NOT NULL,
    "StatusReason" character varying(1023),
    "ScoredAt" timestamp with time zone,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: IngredientContainerSize_Id_seq; Type: SEQUENCE; Schema: nutrient; Owner: -
--

ALTER TABLE nutrient."IngredientContainerSize" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME nutrient."IngredientContainerSize_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: IngredientNutrient; Type: TABLE; Schema: nutrient; Owner: -
--

CREATE TABLE nutrient."IngredientNutrient" (
    "Id" bigint NOT NULL,
    "IngredientId" bigint NOT NULL,
    "NutrientId" bigint NOT NULL,
    "Amount" numeric(18,4) NOT NULL,
    "MeasurementId" bigint NOT NULL,
    "FdcId" character varying(255),
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: IngredientNutrient_Id_seq; Type: SEQUENCE; Schema: nutrient; Owner: -
--

ALTER TABLE nutrient."IngredientNutrient" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME nutrient."IngredientNutrient_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: Nutrient; Type: TABLE; Schema: nutrient; Owner: -
--

CREATE TABLE nutrient."Nutrient" (
    "Id" bigint NOT NULL,
    "Name" character varying(255) NOT NULL,
    "Description" character varying(1023),
    "Rank" numeric(18,4),
    "DefaultMeasurementId" bigint NOT NULL,
    "ParentNutrientId" bigint,
    "FdcId" character varying(50),
    "IsMicronutrient" boolean,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: NutrientGuideline; Type: TABLE; Schema: nutrient; Owner: -
--

CREATE TABLE nutrient."NutrientGuideline" (
    "Id" bigint NOT NULL,
    "NutrientId" bigint NOT NULL,
    "GoalTypeId" bigint NOT NULL,
    "MeasurementId" bigint NOT NULL,
    "MinAmount" numeric(18,4),
    "MaxAmount" numeric(18,4),
    "RecommendedAmount" numeric(18,4),
    "Notes" text,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: NutrientGuideline_Id_seq; Type: SEQUENCE; Schema: nutrient; Owner: -
--

ALTER TABLE nutrient."NutrientGuideline" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME nutrient."NutrientGuideline_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: Nutrient_Id_seq; Type: SEQUENCE; Schema: nutrient; Owner: -
--

ALTER TABLE nutrient."Nutrient" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME nutrient."Nutrient_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: ApiToken; Type: TABLE; Schema: person; Owner: -
--

CREATE TABLE person."ApiToken" (
    "Id" bigint NOT NULL,
    "UserId" character varying(450) NOT NULL,
    "Name" character varying(255) NOT NULL,
    "Description" character varying(500),
    "TokenHash" character varying(128) NOT NULL,
    "LastUsedDate" timestamp with time zone,
    "IsActive" boolean DEFAULT true NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: ApiToken_Id_seq; Type: SEQUENCE; Schema: person; Owner: -
--

ALTER TABLE person."ApiToken" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME person."ApiToken_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: Invitation; Type: TABLE; Schema: person; Owner: -
--

CREATE TABLE person."Invitation" (
    "Id" bigint NOT NULL,
    "Code" character varying(50) NOT NULL,
    "InviterPersonId" bigint NOT NULL,
    "InviteePersonId" bigint,
    "IsUsed" boolean NOT NULL,
    "UsedAt" timestamp with time zone,
    "Notes" character varying(2047),
    "InvitationType" character varying(255) NOT NULL,
    "PlanId" bigint,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint,
    "ExpirationDate" timestamp with time zone
);


--
-- Name: Invitation_Id_seq; Type: SEQUENCE; Schema: person; Owner: -
--

ALTER TABLE person."Invitation" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME person."Invitation_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: Person; Type: TABLE; Schema: person; Owner: -
--

CREATE TABLE person."Person" (
    "Id" bigint NOT NULL,
    "Name" character varying(255) NOT NULL,
    "UserId" text,
    "Email" character varying(255),
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: PersonAttribute; Type: TABLE; Schema: person; Owner: -
--

CREATE TABLE person."PersonAttribute" (
    "Id" bigint NOT NULL,
    "PersonId" bigint NOT NULL,
    "AttributeTypeId" bigint NOT NULL,
    "Value" character varying(255) NOT NULL,
    "OnDate" date,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: PersonAttribute_Id_seq; Type: SEQUENCE; Schema: person; Owner: -
--

ALTER TABLE person."PersonAttribute" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME person."PersonAttribute_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: Person_Id_seq; Type: SEQUENCE; Schema: person; Owner: -
--

ALTER TABLE person."Person" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME person."Person_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: DietFoodFact; Type: TABLE; Schema: plan; Owner: -
--

CREATE TABLE plan."DietFoodFact" (
    "SetId" bigint NOT NULL,
    "IngredientId" bigint NOT NULL,
    "Verdict" smallint NOT NULL,
    "CriterionId" bigint,
    "CriterionIds" character varying(1023),
    "Source" character varying(16)
);


--
-- Name: DietFoodState; Type: TABLE; Schema: plan; Owner: -
--

CREATE TABLE plan."DietFoodState" (
    "BuildId" bigint NOT NULL,
    "IngredientId" bigint NOT NULL,
    "Fingerprint" bigint NOT NULL,
    "ComputedAt" timestamp with time zone NOT NULL
);


--
-- Name: DietGateBuild; Type: TABLE; Schema: plan; Owner: -
--

CREATE TABLE plan."DietGateBuild" (
    "Id" bigint NOT NULL,
    "Version" character varying(1023) NOT NULL,
    "State" character varying(16) NOT NULL,
    "StartedAt" timestamp with time zone NOT NULL,
    "CompletedAt" timestamp with time zone,
    "FoodSeconds" double precision,
    "RecipeSeconds" double precision,
    "TotalSeconds" double precision,
    "Foods" integer NOT NULL,
    "Recipes" integer NOT NULL,
    "Sets" integer NOT NULL,
    "LastCycleAt" timestamp with time zone,
    "LastCycleSeconds" double precision,
    "LastCycleFoods" integer NOT NULL,
    "LastCycleRecipes" integer NOT NULL,
    "Note" character varying(2047)
);


--
-- Name: DietGateBuild_Id_seq; Type: SEQUENCE; Schema: plan; Owner: -
--

ALTER TABLE plan."DietGateBuild" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME plan."DietGateBuild_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: DietGateSet; Type: TABLE; Schema: plan; Owner: -
--

CREATE TABLE plan."DietGateSet" (
    "Id" bigint NOT NULL,
    "BuildId" bigint NOT NULL,
    "CriteriaKey" character varying(64) NOT NULL,
    "RestrictionTypeId" bigint NOT NULL,
    "MinimumSeverity" integer NOT NULL,
    "Severe" boolean NOT NULL,
    "Criteria" text NOT NULL,
    "State" character varying(16) NOT NULL,
    "BuiltAt" timestamp with time zone,
    "FoodSeconds" double precision,
    "RecipeSeconds" double precision,
    "Foods" integer NOT NULL,
    "RecipesContaining" integer NOT NULL,
    "RecipesUnknown" integer NOT NULL
);


--
-- Name: DietGateSet_Id_seq; Type: SEQUENCE; Schema: plan; Owner: -
--

ALTER TABLE plan."DietGateSet" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME plan."DietGateSet_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: DietGateWrite; Type: TABLE; Schema: plan; Owner: -
--

CREATE TABLE plan."DietGateWrite" (
    "Id" bigint NOT NULL,
    "RecipeId" bigint,
    "IngredientId" bigint,
    "WrittenAt" timestamp with time zone DEFAULT now() NOT NULL,
    "Tx" xid8 DEFAULT pg_current_xact_id() NOT NULL
);


--
-- Name: DietGateWrite_Id_seq; Type: SEQUENCE; Schema: plan; Owner: -
--

ALTER TABLE plan."DietGateWrite" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME plan."DietGateWrite_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: DietRecipeFlag; Type: TABLE; Schema: plan; Owner: -
--

CREATE TABLE plan."DietRecipeFlag" (
    "SetId" bigint NOT NULL,
    "RecipeId" bigint NOT NULL,
    "Verdict" smallint NOT NULL,
    "Reason" smallint NOT NULL,
    "IngredientId" bigint,
    "CriterionId" bigint
);


--
-- Name: DietRecipeState; Type: TABLE; Schema: plan; Owner: -
--

CREATE TABLE plan."DietRecipeState" (
    "BuildId" bigint NOT NULL,
    "RecipeId" bigint NOT NULL,
    "Fingerprint" bigint NOT NULL,
    "ComputedAt" timestamp with time zone NOT NULL,
    "ReadXmin" xid8
);


--
-- Name: EnrollmentEvent; Type: TABLE; Schema: plan; Owner: -
--

CREATE TABLE plan."EnrollmentEvent" (
    "Id" bigint NOT NULL,
    "HouseholdId" bigint NOT NULL,
    "PersonId" bigint NOT NULL,
    "InviteTokenId" bigint,
    "EventType" character varying(50) NOT NULL,
    "ManagedBy" character varying(100),
    "TemplateRef" character varying(200),
    "ProcessedAt" timestamp with time zone,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: EnrollmentEvent_Id_seq; Type: SEQUENCE; Schema: plan; Owner: -
--

ALTER TABLE plan."EnrollmentEvent" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME plan."EnrollmentEvent_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: FoodGroupRule; Type: TABLE; Schema: plan; Owner: -
--

CREATE TABLE plan."FoodGroupRule" (
    "Id" bigint NOT NULL,
    "HouseholdId" bigint NOT NULL,
    "FoodGroupId" bigint NOT NULL,
    "MinServings" numeric(6,2) NOT NULL,
    "Timeframe" integer NOT NULL,
    "MealTypeId" bigint,
    "IsActive" boolean DEFAULT true NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: FoodGroupRule_Id_seq; Type: SEQUENCE; Schema: plan; Owner: -
--

ALTER TABLE plan."FoodGroupRule" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME plan."FoodGroupRule_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: Goal; Type: TABLE; Schema: plan; Owner: -
--

CREATE TABLE plan."Goal" (
    "Id" bigint NOT NULL,
    "PlanId" bigint NOT NULL,
    "Name" character varying(255) NOT NULL,
    "Description" character varying(2047) NOT NULL,
    "GoalTypeId" bigint,
    "BeginDate" date,
    "EndDate" date,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: GoalItem; Type: TABLE; Schema: plan; Owner: -
--

CREATE TABLE plan."GoalItem" (
    "Id" bigint NOT NULL,
    "GoalId" bigint NOT NULL,
    "Name" character varying(255) NOT NULL,
    "Description" character varying(2047) NOT NULL,
    "IsQuantifiable" boolean NOT NULL,
    "IngredientId" bigint,
    "NutrientId" bigint,
    "TimeframeTypeId" bigint,
    "MeasurementId" bigint,
    "MeasurementMinimum" numeric(18,2),
    "MeasurementMaximum" numeric(18,2),
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: GoalItem_Id_seq; Type: SEQUENCE; Schema: plan; Owner: -
--

ALTER TABLE plan."GoalItem" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME plan."GoalItem_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: Goal_Id_seq; Type: SEQUENCE; Schema: plan; Owner: -
--

ALTER TABLE plan."Goal" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME plan."Goal_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: Household; Type: TABLE; Schema: plan; Owner: -
--

CREATE TABLE plan."Household" (
    "Id" bigint NOT NULL,
    "Name" character varying(255) NOT NULL,
    "Slug" character varying(255),
    "Description" character varying(2047),
    "ManagedBy" character varying(100),
    "IsPersonal" boolean DEFAULT false NOT NULL,
    "HouseholdGroupId" bigint NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: HouseholdCookbook; Type: TABLE; Schema: plan; Owner: -
--

CREATE TABLE plan."HouseholdCookbook" (
    "Id" bigint NOT NULL,
    "HouseholdId" bigint NOT NULL,
    "Name" character varying(255) NOT NULL,
    "Description" character varying(2047),
    "Slug" character varying(255),
    "IsPublic" boolean NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: HouseholdCookbookRecipe; Type: TABLE; Schema: plan; Owner: -
--

CREATE TABLE plan."HouseholdCookbookRecipe" (
    "Id" bigint NOT NULL,
    "HouseholdCookbookId" bigint NOT NULL,
    "RecipeId" bigint NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: HouseholdCookbookRecipe_Id_seq; Type: SEQUENCE; Schema: plan; Owner: -
--

ALTER TABLE plan."HouseholdCookbookRecipe" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME plan."HouseholdCookbookRecipe_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: HouseholdCookbook_Id_seq; Type: SEQUENCE; Schema: plan; Owner: -
--

ALTER TABLE plan."HouseholdCookbook" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME plan."HouseholdCookbook_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: HouseholdEntityPlanEntity; Type: TABLE; Schema: plan; Owner: -
--

CREATE TABLE plan."HouseholdEntityPlanEntity" (
    "HouseholdEntityId" bigint NOT NULL,
    "PlansId" bigint NOT NULL
);


--
-- Name: HouseholdEventNotifier; Type: TABLE; Schema: plan; Owner: -
--

CREATE TABLE plan."HouseholdEventNotifier" (
    "Id" bigint NOT NULL,
    "HouseholdId" bigint NOT NULL,
    "Name" character varying(255) NOT NULL,
    "EventType" character varying(255),
    "NotificationType" character varying(255),
    "Configuration" text,
    "IsActive" boolean NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: HouseholdEventNotifier_Id_seq; Type: SEQUENCE; Schema: plan; Owner: -
--

ALTER TABLE plan."HouseholdEventNotifier" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME plan."HouseholdEventNotifier_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: HouseholdGroup; Type: TABLE; Schema: plan; Owner: -
--

CREATE TABLE plan."HouseholdGroup" (
    "Id" bigint NOT NULL,
    "Name" character varying(255) NOT NULL,
    "Description" character varying(2047),
    "Slug" character varying(255),
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: HouseholdGroup_Id_seq; Type: SEQUENCE; Schema: plan; Owner: -
--

ALTER TABLE plan."HouseholdGroup" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME plan."HouseholdGroup_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: HouseholdIngredient; Type: TABLE; Schema: plan; Owner: -
--

CREATE TABLE plan."HouseholdIngredient" (
    "Id" bigint NOT NULL,
    "HouseholdId" bigint NOT NULL,
    "IngredientId" bigint NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: HouseholdIngredient_Id_seq; Type: SEQUENCE; Schema: plan; Owner: -
--

ALTER TABLE plan."HouseholdIngredient" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME plan."HouseholdIngredient_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: HouseholdInviteToken; Type: TABLE; Schema: plan; Owner: -
--

CREATE TABLE plan."HouseholdInviteToken" (
    "Id" bigint NOT NULL,
    "HouseholdId" bigint,
    "Token" character varying(255) NOT NULL,
    "Kind" character varying(50) DEFAULT 'household_join'::character varying NOT NULL,
    "ManagedBy" character varying(100),
    "TemplateRef" character varying(200),
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint,
    "ExpirationDate" timestamp with time zone,
    "UsesLeft" integer
);


--
-- Name: HouseholdInviteToken_Id_seq; Type: SEQUENCE; Schema: plan; Owner: -
--

ALTER TABLE plan."HouseholdInviteToken" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME plan."HouseholdInviteToken_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: HouseholdMember; Type: TABLE; Schema: plan; Owner: -
--

CREATE TABLE plan."HouseholdMember" (
    "Id" bigint NOT NULL,
    "HouseholdId" bigint NOT NULL,
    "PersonId" bigint NOT NULL,
    "Role" character varying(50) NOT NULL,
    "JoinedDate" timestamp with time zone,
    "LeftDate" timestamp with time zone,
    "IsActive" boolean NOT NULL,
    "IsAdmin" boolean NOT NULL,
    "CanManage" boolean NOT NULL,
    "CanInvite" boolean NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: HouseholdMember_Id_seq; Type: SEQUENCE; Schema: plan; Owner: -
--

ALTER TABLE plan."HouseholdMember" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME plan."HouseholdMember_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: HouseholdPreference; Type: TABLE; Schema: plan; Owner: -
--

CREATE TABLE plan."HouseholdPreference" (
    "Id" bigint NOT NULL,
    "HouseholdId" bigint NOT NULL,
    "PreferenceKey" character varying(255) NOT NULL,
    "PreferenceValue" text,
    "DataType" character varying(255),
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: HouseholdPreference_Id_seq; Type: SEQUENCE; Schema: plan; Owner: -
--

ALTER TABLE plan."HouseholdPreference" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME plan."HouseholdPreference_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: HouseholdRecipe; Type: TABLE; Schema: plan; Owner: -
--

CREATE TABLE plan."HouseholdRecipe" (
    "Id" bigint NOT NULL,
    "HouseholdId" bigint NOT NULL,
    "RecipeId" bigint NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: HouseholdRecipeAction; Type: TABLE; Schema: plan; Owner: -
--

CREATE TABLE plan."HouseholdRecipeAction" (
    "Id" bigint NOT NULL,
    "HouseholdId" bigint NOT NULL,
    "RecipeId" bigint NOT NULL,
    "ActorId" bigint NOT NULL,
    "ActionType" character varying(100) NOT NULL,
    "Description" character varying(2047),
    "Details" text,
    "ActionDate" timestamp with time zone,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: HouseholdRecipeAction_Id_seq; Type: SEQUENCE; Schema: plan; Owner: -
--

ALTER TABLE plan."HouseholdRecipeAction" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME plan."HouseholdRecipeAction_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: HouseholdRecipe_Id_seq; Type: SEQUENCE; Schema: plan; Owner: -
--

ALTER TABLE plan."HouseholdRecipe" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME plan."HouseholdRecipe_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: HouseholdTool; Type: TABLE; Schema: plan; Owner: -
--

CREATE TABLE plan."HouseholdTool" (
    "Id" bigint NOT NULL,
    "HouseholdId" bigint NOT NULL,
    "ToolId" bigint NOT NULL,
    "IsAvailable" boolean NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: HouseholdTool_Id_seq; Type: SEQUENCE; Schema: plan; Owner: -
--

ALTER TABLE plan."HouseholdTool" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME plan."HouseholdTool_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: HouseholdWebhook; Type: TABLE; Schema: plan; Owner: -
--

CREATE TABLE plan."HouseholdWebhook" (
    "Id" bigint NOT NULL,
    "HouseholdId" bigint NOT NULL,
    "Name" character varying(255) NOT NULL,
    "Url" character varying(2047) NOT NULL,
    "EventType" character varying(255),
    "IsActive" boolean NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: HouseholdWebhook_Id_seq; Type: SEQUENCE; Schema: plan; Owner: -
--

ALTER TABLE plan."HouseholdWebhook" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME plan."HouseholdWebhook_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: Household_Id_seq; Type: SEQUENCE; Schema: plan; Owner: -
--

ALTER TABLE plan."Household" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME plan."Household_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: MacroGoal; Type: TABLE; Schema: plan; Owner: -
--

CREATE TABLE plan."MacroGoal" (
    "Id" bigint NOT NULL,
    "PersonId" bigint,
    "HouseholdId" bigint,
    "CaloriesTarget" numeric(8,1),
    "ProteinGramsTarget" numeric(7,1),
    "CarbGramsTarget" numeric(7,1),
    "FatGramsTarget" numeric(7,1),
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint,
    CONSTRAINT "CK_MacroGoal_single_owner" CHECK ((("PersonId" IS NULL) <> ("HouseholdId" IS NULL)))
);


--
-- Name: MacroGoal_Id_seq; Type: SEQUENCE; Schema: plan; Owner: -
--

ALTER TABLE plan."MacroGoal" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME plan."MacroGoal_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: Meal; Type: TABLE; Schema: plan; Owner: -
--

CREATE TABLE plan."Meal" (
    "Id" bigint NOT NULL,
    "PlanId" bigint NOT NULL,
    "MealTypeId" bigint NOT NULL,
    date date NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: MealPlan; Type: TABLE; Schema: plan; Owner: -
--

CREATE TABLE plan."MealPlan" (
    "Id" bigint NOT NULL,
    "HouseholdId" bigint NOT NULL,
    "AuthorId" bigint NOT NULL,
    "Date" date NOT NULL,
    "MealTypeId" bigint NOT NULL,
    "RecipeId" bigint,
    "IngredientId" bigint,
    "Quantity" numeric(9,2),
    "MeasurementId" bigint,
    "Note" character varying(2047),
    "Title" character varying(255),
    "CompletedDate" date,
    "ShoppingCompletedAt" timestamp with time zone,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint,
    CONSTRAINT "CK_MealPlan_recipe_xor_ingredient" CHECK ((NOT (("RecipeId" IS NOT NULL) AND ("IngredientId" IS NOT NULL))))
);


--
-- Name: MealPlanExclusion; Type: TABLE; Schema: plan; Owner: -
--

CREATE TABLE plan."MealPlanExclusion" (
    "Id" bigint NOT NULL,
    "HouseholdId" bigint NOT NULL,
    "PersonId" bigint NOT NULL,
    "Date" date NOT NULL,
    "MealTypeId" bigint,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: MealPlanExclusion_Id_seq; Type: SEQUENCE; Schema: plan; Owner: -
--

ALTER TABLE plan."MealPlanExclusion" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME plan."MealPlanExclusion_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: MealPlanRule; Type: TABLE; Schema: plan; Owner: -
--

CREATE TABLE plan."MealPlanRule" (
    "Id" bigint NOT NULL,
    "HouseholdId" bigint NOT NULL,
    "MealTypeId" bigint,
    "DayOfWeekId" bigint,
    "QueryFilter" character varying(2047),
    "MaxRecipes" integer,
    "IsActive" boolean NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: MealPlanRule_Id_seq; Type: SEQUENCE; Schema: plan; Owner: -
--

ALTER TABLE plan."MealPlanRule" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME plan."MealPlanRule_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: MealPlan_Id_seq; Type: SEQUENCE; Schema: plan; Owner: -
--

ALTER TABLE plan."MealPlan" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME plan."MealPlan_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: Meal_Id_seq; Type: SEQUENCE; Schema: plan; Owner: -
--

ALTER TABLE plan."Meal" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME plan."Meal_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: MemberPolicy; Type: TABLE; Schema: plan; Owner: -
--

CREATE TABLE plan."MemberPolicy" (
    "Id" bigint NOT NULL,
    "HouseholdId" bigint NOT NULL,
    "PersonId" bigint NOT NULL,
    "FeatureGates" jsonb DEFAULT '{}'::jsonb NOT NULL,
    "FrequencyCaps" jsonb DEFAULT '[]'::jsonb NOT NULL,
    "CuratedOnly" boolean DEFAULT false NOT NULL,
    "UpdatedBy" character varying(100),
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: MemberPolicy_Id_seq; Type: SEQUENCE; Schema: plan; Owner: -
--

ALTER TABLE plan."MemberPolicy" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME plan."MemberPolicy_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: Plan; Type: TABLE; Schema: plan; Owner: -
--

CREATE TABLE plan."Plan" (
    "Id" bigint NOT NULL,
    "Name" character varying(255) NOT NULL,
    "Description" character varying(2047),
    "StartDate" date NOT NULL,
    "EndDate" date,
    "InvitationCode" character varying(50),
    "CurationStatusId" bigint NOT NULL,
    "AuthorId" bigint NOT NULL,
    "DateSubmittedForCuration" timestamp with time zone,
    "DateCurationCompleted" timestamp with time zone,
    "ParentPlanId" bigint,
    "Version" bigint NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: PlanParticipant; Type: TABLE; Schema: plan; Owner: -
--

CREATE TABLE plan."PlanParticipant" (
    "PlanId" bigint NOT NULL,
    "PersonId" bigint NOT NULL,
    "RoleRefId" bigint NOT NULL,
    "JoinedDate" timestamp with time zone NOT NULL,
    "IsAdmin" boolean NOT NULL,
    "CanManage" boolean NOT NULL,
    "CanInvite" boolean NOT NULL,
    "Id" bigint DEFAULT 0 NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: Plan_Id_seq; Type: SEQUENCE; Schema: plan; Owner: -
--

ALTER TABLE plan."Plan" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME plan."Plan_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: PolicyContractVersion; Type: TABLE; Schema: plan; Owner: -
--

CREATE TABLE plan."PolicyContractVersion" (
    "Id" bigint NOT NULL,
    "Version" integer NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: PolicyContractVersion_Id_seq; Type: SEQUENCE; Schema: plan; Owner: -
--

ALTER TABLE plan."PolicyContractVersion" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME plan."PolicyContractVersion_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: RecipeDietJudgedHold; Type: TABLE; Schema: plan; Owner: -
--

CREATE TABLE plan."RecipeDietJudgedHold" (
    "Id" bigint NOT NULL,
    "RecipeId" bigint NOT NULL,
    "RestrictionTypeId" bigint NOT NULL,
    "Food" character varying(100) NOT NULL,
    "JudgedBy" character varying(100) NOT NULL,
    "JudgedAt" timestamp with time zone NOT NULL,
    "Evidence" character varying(255) NOT NULL,
    "LoadedAt" timestamp with time zone NOT NULL,
    "LoadedByPersonId" bigint NOT NULL
);


--
-- Name: RecipeDietJudgedHold_Id_seq; Type: SEQUENCE; Schema: plan; Owner: -
--

ALTER TABLE plan."RecipeDietJudgedHold" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME plan."RecipeDietJudgedHold_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: RecipeDietReading; Type: TABLE; Schema: plan; Owner: -
--

CREATE TABLE plan."RecipeDietReading" (
    "RecipeId" bigint NOT NULL,
    "Model" character varying(100) NOT NULL,
    "PromptSignature" character varying(32) NOT NULL,
    "TextSignature" character varying(32) NOT NULL,
    "StoreVersion" character varying(64) NOT NULL,
    "Readable" boolean NOT NULL,
    "Complete" boolean NOT NULL,
    "Verdicts" character varying(32) NOT NULL,
    "Answer" jsonb,
    "Seconds" double precision NOT NULL,
    "ReadAt" timestamp with time zone NOT NULL
);


--
-- Name: RecipeDietThirdReading; Type: TABLE; Schema: plan; Owner: -
--

CREATE TABLE plan."RecipeDietThirdReading" (
    "Id" bigint NOT NULL,
    "RecipeId" bigint NOT NULL,
    "RestrictionTypeId" bigint NOT NULL,
    "TextSignature" character varying(32) NOT NULL,
    "Reader" character varying(100) NOT NULL,
    "ReaderVersion" character varying(100) NOT NULL,
    "ReadAt" timestamp with time zone NOT NULL,
    "Clear" boolean NOT NULL,
    "Food" character varying(100),
    "Evidence" character varying(255) NOT NULL,
    "ImportedAt" timestamp with time zone NOT NULL,
    "ImportedByPersonId" bigint NOT NULL
);


--
-- Name: RecipeDietThirdReading_Id_seq; Type: SEQUENCE; Schema: plan; Owner: -
--

ALTER TABLE plan."RecipeDietThirdReading" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME plan."RecipeDietThirdReading_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: Restriction; Type: TABLE; Schema: plan; Owner: -
--

CREATE TABLE plan."Restriction" (
    "Id" bigint NOT NULL,
    "PlanId" bigint,
    "PersonId" bigint,
    "Name" character varying(255) NOT NULL,
    "Description" character varying(2047),
    "RestrictionTypeId" bigint,
    "IngredientId" bigint,
    "NutrientId" bigint,
    "Severity" integer,
    "BeginDate" date,
    "EndDate" date,
    "Locked" boolean DEFAULT false NOT NULL,
    "LockedBy" character varying(100),
    "PersonEntityId" bigint,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint,
    CONSTRAINT "CHK_Restriction_PersonOrPlan" CHECK ((("PersonId" IS NOT NULL) OR ("PlanId" IS NOT NULL)))
);


--
-- Name: RestrictionCriterion; Type: TABLE; Schema: plan; Owner: -
--

CREATE TABLE plan."RestrictionCriterion" (
    "Id" bigint NOT NULL,
    "RestrictionTypeId" bigint NOT NULL,
    "IngredientId" bigint,
    "IngredientPattern" character varying(255),
    "NutrientId" bigint,
    "MaxAmountPerServing" numeric(12,4),
    "Severity" integer DEFAULT 3 NOT NULL,
    "Notes" character varying(1023),
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: RestrictionCriterion_Id_seq; Type: SEQUENCE; Schema: plan; Owner: -
--

ALTER TABLE plan."RestrictionCriterion" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME plan."RestrictionCriterion_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: Restriction_Id_seq; Type: SEQUENCE; Schema: plan; Owner: -
--

ALTER TABLE plan."Restriction" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME plan."Restriction_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: meal_recipe_index; Type: TABLE; Schema: plan; Owner: -
--

CREATE TABLE plan.meal_recipe_index (
    "MealId" bigint NOT NULL,
    "RecipeId" bigint NOT NULL
);


--
-- Name: DataProcessingLog; Type: TABLE; Schema: privacy; Owner: -
--

CREATE TABLE privacy."DataProcessingLog" (
    "Id" bigint NOT NULL,
    "ActionType" text NOT NULL,
    "ActorId" bigint NOT NULL,
    "Timestamp" timestamp with time zone NOT NULL,
    "Details" text NOT NULL,
    "IpAddress" text NOT NULL,
    "UserAgent" text NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint,
    "PersonId" bigint NOT NULL
);


--
-- Name: DataProcessingLog_Id_seq; Type: SEQUENCE; Schema: privacy; Owner: -
--

ALTER TABLE privacy."DataProcessingLog" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME privacy."DataProcessingLog_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: PrivacyRequest; Type: TABLE; Schema: privacy; Owner: -
--

CREATE TABLE privacy."PrivacyRequest" (
    "Id" bigint NOT NULL,
    "RequestType" text NOT NULL,
    "Status" text NOT NULL,
    "RequestTimestamp" timestamp with time zone NOT NULL,
    "CompletionTimestamp" timestamp with time zone,
    "RequestDetails" text NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint,
    "PersonId" bigint NOT NULL
);


--
-- Name: PrivacyRequest_Id_seq; Type: SEQUENCE; Schema: privacy; Owner: -
--

ALTER TABLE privacy."PrivacyRequest" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME privacy."PrivacyRequest_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: UserConsent; Type: TABLE; Schema: privacy; Owner: -
--

CREATE TABLE privacy."UserConsent" (
    "Id" bigint NOT NULL,
    "ConsentType" text NOT NULL,
    "IsConsented" boolean NOT NULL,
    "ConsentTimestamp" timestamp with time zone NOT NULL,
    "ConsentVersion" text NOT NULL,
    "LegalBasis" text NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint,
    "PersonId" bigint NOT NULL
);


--
-- Name: UserConsent_Id_seq; Type: SEQUENCE; Schema: privacy; Owner: -
--

ALTER TABLE privacy."UserConsent" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME privacy."UserConsent_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: Audience; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."Audience" (
    "Id" bigint NOT NULL,
    "Name" character varying(200) NOT NULL,
    "OwnerPersonId" bigint NOT NULL,
    "ManagedBy" character varying(100),
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: AudienceMember; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."AudienceMember" (
    "Id" bigint NOT NULL,
    "AudienceId" bigint NOT NULL,
    "HouseholdId" bigint NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: AudienceMember_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."AudienceMember" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."AudienceMember_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: Audience_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."Audience" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."Audience_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: Category; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."Category" (
    "Id" bigint NOT NULL,
    "Name" character varying(100) NOT NULL,
    "Description" character varying(500),
    "Color" text,
    "Icon" text,
    "CurationStatusId" bigint NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: Category_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."Category" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."Category_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: DishGroup; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."DishGroup" (
    "Id" bigint NOT NULL,
    "Name" character varying(200) NOT NULL,
    "Slug" character varying(200) NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: DishGroup_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."DishGroup" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."DishGroup_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: Ingredient; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."Ingredient" (
    "Id" bigint NOT NULL,
    "Name" character varying(2047) NOT NULL,
    "Description" text,
    "PluralName" character varying(2047),
    "FdcId" character varying(255),
    "FdcDataType" character varying(255) NOT NULL,
    "NameNormalized" character varying(2047),
    "PluralNameNormalized" character varying(2047),
    "CurationStatusId" bigint NOT NULL,
    "AuthorId" bigint,
    "LabelId" bigint,
    "FoodGroupId" bigint,
    "IsWholeFood" boolean,
    "ReferenceServingGrams" numeric(9,2),
    "GramsPerMilliliter" numeric(7,4),
    "GramsPerItem" numeric(9,2),
    "GtinUpc" character varying(32),
    "FdcCategoryId" integer,
    "FdcCategory" character varying(255),
    "EnergyCheck" character varying(64),
    "AdmissionReason" character varying(255),
    "AgreeingSources" integer,
    "DisagreeingSources" integer,
    "OnHand" boolean,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: IngredientAlias; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."IngredientAlias" (
    "IngredientId" bigint NOT NULL,
    "AliasName" character varying(511) NOT NULL,
    "SourceContext" character varying(2047),
    "Id" bigint DEFAULT 0 NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: IngredientComponent; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."IngredientComponent" (
    "Id" bigint NOT NULL,
    "IngredientId" bigint NOT NULL,
    "ComponentIngredientId" bigint NOT NULL,
    "SortOrder" integer DEFAULT 0 NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: IngredientComponent_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."IngredientComponent" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."IngredientComponent_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: IngredientContents; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."IngredientContents" (
    "Id" bigint NOT NULL,
    "IngredientId" bigint NOT NULL,
    "HouseholdId" bigint,
    "VerificationId" bigint,
    "Source" character varying(255) NOT NULL,
    "Statement" text NOT NULL,
    "Outcome" character varying(16) NOT NULL,
    "Reason" character varying(255),
    "ReaderVersion" character varying(64) NOT NULL,
    "IngredientsJson" jsonb,
    "AllergensJson" jsonb,
    "Unresolved" integer NOT NULL,
    "Batch" character varying(64) NOT NULL,
    "ReadFromId" bigint,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: IngredientContents_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."IngredientContents" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."IngredientContents_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: IngredientDietFreeze; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."IngredientDietFreeze" (
    "Id" bigint NOT NULL,
    "IngredientId" bigint NOT NULL,
    "Kind" character varying(16) NOT NULL,
    "SourceContext" character varying(2047),
    "AsName" character varying(511),
    "Reading" text NOT NULL,
    "PurgeRunId" bigint,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: IngredientDietFreeze_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."IngredientDietFreeze" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."IngredientDietFreeze_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: IngredientExtras; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."IngredientExtras" (
    "Id" bigint NOT NULL,
    "IngredientId" bigint NOT NULL,
    "Key" character varying(255) NOT NULL,
    "Value" text,
    "DataType" character varying(255),
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: IngredientExtras_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."IngredientExtras" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."IngredientExtras_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: IngredientSubstitution; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."IngredientSubstitution" (
    "Id" bigint NOT NULL,
    "IngredientId" bigint NOT NULL,
    "SubstituteIngredientId" bigint NOT NULL,
    "Ratio" numeric(10,4) DEFAULT 1.0 NOT NULL,
    "Notes" character varying(1023),
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: IngredientSubstitution_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."IngredientSubstitution" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."IngredientSubstitution_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: IngredientVerification; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."IngredientVerification" (
    "Id" bigint NOT NULL,
    "IngredientId" bigint NOT NULL,
    "HouseholdId" bigint,
    "Source" character varying(255) NOT NULL,
    "Status" character varying(20) NOT NULL,
    "Kind" character varying(20) NOT NULL,
    "LabelImagePath" character varying(512),
    "LabelImageData" bytea,
    "LabelImageContentType" character varying(64),
    "OcrText" text,
    "Upc" character varying(32),
    "ServingText" character varying(255),
    "ServingGrams" numeric(9,2),
    "ServingMl" numeric(9,2),
    "ServingsPerContainer" numeric(9,2),
    "PackageGrams" numeric(9,2),
    "PackageMl" numeric(9,2),
    "PiecesPerPackage" numeric(9,2),
    "CupGrams" numeric(9,2),
    "IngredientStatement" text,
    "NutrientsJson" jsonb,
    "Confirmed" boolean DEFAULT false NOT NULL,
    "ConfirmedByPersonId" bigint,
    "ConfirmedAt" timestamp with time zone,
    "LastAskedDate" timestamp with time zone NOT NULL,
    "ReviewedByPersonId" bigint,
    "ReviewedAt" timestamp with time zone,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: IngredientVerification_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."IngredientVerification" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."IngredientVerification_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: IngredientWording; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."IngredientWording" (
    "Id" bigint NOT NULL,
    "Wording" character varying(511) NOT NULL,
    "Verdict" character varying(16) NOT NULL,
    "IngredientId" bigint,
    "FdcCategoryId" integer,
    "CategoryHead" character varying(255),
    "Source" character varying(255) NOT NULL,
    "Batch" character varying(128) NOT NULL,
    "Note" character varying(1023),
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: IngredientWordingRejection; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."IngredientWordingRejection" (
    "Id" bigint NOT NULL,
    "Wording" character varying(511) NOT NULL,
    "Verdict" character varying(16) NOT NULL,
    "IngredientId" bigint,
    "FdcCategoryId" integer,
    "CategoryHead" character varying(255),
    "Reason" character varying(1023) NOT NULL,
    "Source" character varying(255) NOT NULL,
    "EvidenceKey" character varying(128),
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: IngredientWordingRejection_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."IngredientWordingRejection" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."IngredientWordingRejection_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: IngredientWording_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."IngredientWording" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."IngredientWording_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: Ingredient_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."Ingredient" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."Ingredient_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: KitchenToolSuggestion; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."KitchenToolSuggestion" (
    "Id" bigint NOT NULL,
    "Name" character varying(100) NOT NULL,
    "DisplayName" character varying(100) NOT NULL,
    "SuggestedCategory" character varying(100),
    "SeenCount" integer NOT NULL,
    "Status" character varying(20) NOT NULL,
    "ToolId" bigint,
    "MergedIntoId" bigint,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: KitchenToolSuggestionRecipe; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."KitchenToolSuggestionRecipe" (
    "Id" bigint NOT NULL,
    "SuggestionId" bigint NOT NULL,
    "RecipeId" bigint NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: KitchenToolSuggestionRecipe_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."KitchenToolSuggestionRecipe" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."KitchenToolSuggestionRecipe_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: KitchenToolSuggestion_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."KitchenToolSuggestion" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."KitchenToolSuggestion_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: LineGuardHold; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."LineGuardHold" (
    "Id" bigint NOT NULL,
    "RecipeId" bigint NOT NULL,
    "IngredientId" bigint NOT NULL,
    "SortOrder" integer NOT NULL,
    "Origin" character varying(32) NOT NULL,
    "Reason" character varying(64) NOT NULL,
    "RuleVersion" character varying(64) NOT NULL,
    "RawLine" text NOT NULL,
    "StoredFood" character varying(255),
    "StoredQuantity" numeric(18,4) NOT NULL,
    "StoredUnit" character varying(64),
    "StoredKind" character varying(32),
    "RebuiltIngredientId" bigint,
    "RebuiltFood" character varying(255),
    "RebuiltQuantity" numeric(18,4) NOT NULL,
    "RebuiltUnit" character varying(64),
    "RebuiltKind" character varying(32),
    "RebuiltFromMethod" boolean NOT NULL,
    "HeldAt" timestamp with time zone NOT NULL,
    "ResolvedAt" timestamp with time zone,
    "Resolution" character varying(64),
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: LineGuardHold_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."LineGuardHold" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."LineGuardHold_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: ProseStockPhrase; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."ProseStockPhrase" (
    "Hash" bigint NOT NULL,
    "Version" integer NOT NULL,
    "SiteCount" integer NOT NULL
);


--
-- Name: Recipe; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."Recipe" (
    "Id" bigint NOT NULL,
    "Name" character varying(511) NOT NULL,
    "Description" character varying(2047),
    "TotalTime" character varying(100),
    "PrepTime" character varying(100),
    "CookTime" character varying(100),
    "PerformTime" character varying(100),
    "RecipeYield" character varying(100),
    "RecipeYieldQuantity" numeric(18,2),
    "RecipeServings" numeric(18,2),
    "PrepTimeMinutes" bigint,
    "CookTimeMinutes" bigint,
    "Servings" bigint,
    "ServingQuantity" numeric(18,2),
    "ServingQuantityMeasurementId" bigint,
    "CurationStatusId" bigint NOT NULL,
    "AuthorId" bigint NOT NULL,
    "DateSubmittedForCuration" timestamp with time zone,
    "DateCurationCompleted" timestamp with time zone,
    "Version" bigint NOT NULL,
    "ParentRecipeId" bigint,
    "SourceUrl" character varying(2047),
    "SourceSite" character varying(255),
    "ScrapedAtUtc" timestamp with time zone,
    "LicenseStatus" text,
    "SourceAttribution" text,
    "SourceImageUrl" text,
    "ContainsSourceProse" boolean DEFAULT false NOT NULL,
    "ProseWithheld" boolean DEFAULT false NOT NULL,
    "SourceWithheldById" bigint,
    "SourceRights" character varying(24),
    "SourceAiReserved" boolean DEFAULT false NOT NULL,
    "SourceCredit" character varying(1023),
    "ProseCheckVersion" integer,
    "ProseUnsure" boolean DEFAULT false NOT NULL,
    "ProseCopiedSentences" integer DEFAULT 0 NOT NULL,
    "ProseAttempts" integer DEFAULT 0 NOT NULL,
    "ProseLaneVersion" character varying(64),
    "VettingIssues" text,
    "DishGroupId" bigint,
    "ToolsTaggedAt" timestamp with time zone,
    "Visibility" integer DEFAULT 4 NOT NULL,
    "Rating" numeric(3,2),
    "LastMade" timestamp with time zone,
    "Slug" character varying(255),
    "Image" character varying(2047),
    "ImageSourceName" character varying(64),
    "ImageSourceUrl" character varying(1023),
    "ImageAuthor" character varying(255),
    "ImageAuthorUrl" character varying(1023),
    "ImageLicense" character varying(64),
    "ImageLicenseUrl" character varying(1023),
    "ImageSearchedAt" timestamp with time zone,
    "ProseRewriteAttemptedAt" timestamp with time zone,
    "OrgUrl" character varying(255),
    "IsOcrRecipe" boolean,
    "NameNormalized" character varying(511),
    "DescriptionNormalized" character varying(2047),
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: RecipeAsset; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."RecipeAsset" (
    "Id" bigint NOT NULL,
    "RecipeId" bigint NOT NULL,
    "Name" character varying(255) NOT NULL,
    "FileExtension" character varying(100) NOT NULL,
    "Icon" character varying(100) NOT NULL,
    "FileData" bytea NOT NULL,
    "FilePath" character varying(1023),
    "Description" character varying(2047),
    "FileSize" bigint NOT NULL,
    "ContentType" character varying(100),
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: RecipeAsset_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."RecipeAsset" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."RecipeAsset_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: RecipeAudience; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."RecipeAudience" (
    "Id" bigint NOT NULL,
    "RecipeId" bigint NOT NULL,
    "AudienceId" bigint NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: RecipeAudience_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."RecipeAudience" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."RecipeAudience_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: RecipeAugmentation; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."RecipeAugmentation" (
    "Id" bigint NOT NULL,
    "RecipeId" bigint NOT NULL,
    "IngredientId" bigint NOT NULL,
    "Quantity" numeric(10,4),
    "MeasurementId" bigint,
    "FlavorEffect" character varying(1023) NOT NULL,
    "Instructions" character varying(4095),
    "InsertAfterStepNumber" integer,
    "NewTemperatureFahrenheit" integer,
    "DurationDeltaMinutes" integer,
    "CurationStatusId" bigint NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: RecipeAugmentation_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."RecipeAugmentation" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."RecipeAugmentation_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: RecipeBulkOperationProgress; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."RecipeBulkOperationProgress" (
    "Id" bigint NOT NULL,
    "OperationId" bigint NOT NULL,
    "Status" character varying(50) NOT NULL,
    "Progress" integer NOT NULL,
    "TotalItems" integer NOT NULL,
    "ProcessedItems" integer NOT NULL,
    "SuccessCount" integer NOT NULL,
    "ErrorCount" integer NOT NULL,
    "StartTime" timestamp with time zone NOT NULL,
    "EstimatedCompletionTime" timestamp with time zone,
    "CurrentStep" character varying(255),
    "ErrorMessages" text,
    "ProgressDetails" text,
    "OperationParameters" text,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: RecipeBulkOperationProgress_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."RecipeBulkOperationProgress" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."RecipeBulkOperationProgress_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: RecipeCategory; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."RecipeCategory" (
    "Id" bigint NOT NULL,
    "RecipeId" bigint NOT NULL,
    "CategoryId" bigint NOT NULL,
    "CategoryEntityId" bigint,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: RecipeCategory_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."RecipeCategory" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."RecipeCategory_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: RecipeComment; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."RecipeComment" (
    "Id" bigint NOT NULL,
    "RecipeId" bigint NOT NULL,
    "AuthorId" bigint NOT NULL,
    "Comment" text NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: RecipeComment_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."RecipeComment" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."RecipeComment_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: RecipeImageCandidate; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."RecipeImageCandidate" (
    "Id" bigint NOT NULL,
    "RecipeId" bigint NOT NULL,
    "Status" character varying(16) NOT NULL,
    "SourceKey" character varying(32) NOT NULL,
    "SourceName" character varying(64) NOT NULL,
    "SourceId" character varying(255) NOT NULL,
    "Title" character varying(511),
    "Author" character varying(255),
    "AuthorUrl" character varying(1023),
    "License" character varying(64) NOT NULL,
    "LicenseCode" character varying(16) NOT NULL,
    "LicenseUrl" character varying(1023),
    "LandingUrl" character varying(1023),
    "ImageUrl" character varying(2047),
    "Hotlink" boolean NOT NULL,
    "DownloadLocation" character varying(2047),
    "DownloadTrackedAt" timestamp with time zone,
    "Score" numeric(5,4),
    "ChecksJson" text,
    "Batch" character varying(128),
    "FilePath" character varying(1023),
    "FileData" bytea,
    "ContentType" character varying(100),
    "RecipeAssetId" bigint,
    "ReviewedByPersonId" bigint,
    "ReviewedAt" timestamp with time zone,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: RecipeImageCandidate_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."RecipeImageCandidate" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."RecipeImageCandidate_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: RecipeIngredient; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."RecipeIngredient" (
    "RecipeId" bigint NOT NULL,
    "IngredientId" bigint NOT NULL,
    "SortOrder" integer DEFAULT 0 NOT NULL,
    "Quantity" numeric(18,4) NOT NULL,
    "MeasurementId" bigint NOT NULL,
    "RawLine" text NOT NULL,
    "LineKind" character varying(16),
    "AlcoholRetention" numeric(5,4),
    "AlcoholRetentionBasis" character varying(64),
    "IngredientEntityId" bigint,
    "Id" bigint DEFAULT 0 NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: RecipeNote; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."RecipeNote" (
    "Id" bigint NOT NULL,
    "RecipeId" bigint NOT NULL,
    "AuthorId" bigint NOT NULL,
    "Note" text NOT NULL,
    "IsPublic" boolean NOT NULL,
    "Title" character varying(255),
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: RecipeNote_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."RecipeNote" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."RecipeNote_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: RecipeNutrition; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."RecipeNutrition" (
    "Id" bigint NOT NULL,
    "RecipeId" bigint NOT NULL,
    "NutrientId" bigint NOT NULL,
    "Amount" numeric(18,4) NOT NULL,
    "Unit" character varying(50),
    "DailyValuePercentage" numeric(18,2),
    "DateCalculated" timestamp with time zone,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: RecipeNutritionCheck; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."RecipeNutritionCheck" (
    "RecipeId" bigint NOT NULL,
    "InputPrint" bigint NOT NULL,
    "CheckedAt" timestamp with time zone NOT NULL
);


--
-- Name: RecipeNutrition_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."RecipeNutrition" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."RecipeNutrition_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: RecipePurgeWording; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."RecipePurgeWording" (
    "Id" bigint NOT NULL,
    "KeyHash" character varying(64) NOT NULL,
    "Kind" character varying(16) NOT NULL,
    "RecipeId" bigint NOT NULL,
    "PurgeRunId" bigint,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: RecipePurgeWording_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."RecipePurgeWording" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."RecipePurgeWording_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: RecipeRating; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."RecipeRating" (
    "Id" bigint NOT NULL,
    "RecipeId" bigint NOT NULL,
    "RaterId" bigint NOT NULL,
    "Rating" numeric(3,2) NOT NULL,
    "DateRated" timestamp with time zone,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: RecipeRating_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."RecipeRating" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."RecipeRating_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: RecipeRemoval; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."RecipeRemoval" (
    "Id" bigint NOT NULL,
    "RecipeId" bigint NOT NULL,
    "RunId" bigint NOT NULL,
    "ScrapingSourceId" bigint NOT NULL,
    "Host" character varying(253) NOT NULL,
    "SourceUrl" character varying(2047) NOT NULL,
    "UrlKey" character varying(2047) NOT NULL,
    "Title" character varying(1023) NOT NULL,
    "RightsClass" character varying(24) NOT NULL,
    "WasDeleted" boolean NOT NULL,
    "RetiredAtUtc" timestamp with time zone NOT NULL,
    "RetiredByPersonId" bigint NOT NULL,
    "LinesRetired" integer NOT NULL,
    "StepsRetired" integer NOT NULL,
    "DocumentsRetired" integer NOT NULL,
    "UndoneAtUtc" timestamp with time zone,
    "UndoneByPersonId" bigint,
    "PurgedAtUtc" timestamp with time zone,
    "PurgedByPersonId" bigint,
    "PurgeRunId" bigint,
    "PurgeSummary" text,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: RecipeRemovalRun; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."RecipeRemovalRun" (
    "Id" bigint NOT NULL,
    "Kind" character varying(16) NOT NULL,
    "Stamp" timestamp with time zone NOT NULL,
    "ScrapingSourceId" bigint,
    "UndoesStamp" timestamp with time zone,
    "PersonId" bigint NOT NULL,
    "Reason" character varying(1023),
    "Planned" integer NOT NULL,
    "Done" integer NOT NULL,
    "Skipped" integer NOT NULL,
    "StartedAtUtc" timestamp with time zone NOT NULL,
    "FinishedAtUtc" timestamp with time zone,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: RecipeRemovalRun_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."RecipeRemovalRun" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."RecipeRemovalRun_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: RecipeRemoval_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."RecipeRemoval" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."RecipeRemoval_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: RecipeReprocessJournal; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."RecipeReprocessJournal" (
    "Id" bigint NOT NULL,
    "RecipeId" bigint NOT NULL,
    "BatchId" character varying(64) NOT NULL,
    "Kind" character varying(32) NOT NULL,
    "RuleVersion" character varying(64) NOT NULL,
    "SourceDocumentId" bigint,
    "OldRows" jsonb,
    "NewRows" jsonb,
    "OldSteps" jsonb,
    "NewSteps" jsonb,
    "OldRecipe" jsonb,
    "NewRecipe" jsonb,
    "KeptRecipeId" bigint,
    "UndoneAt" timestamp with time zone,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: RecipeReprocessJournal_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."RecipeReprocessJournal" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."RecipeReprocessJournal_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: RecipeSettings; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."RecipeSettings" (
    "Id" bigint NOT NULL,
    "RecipeId" bigint NOT NULL,
    "SettingKey" character varying(255),
    "SettingValue" text,
    "SettingType" character varying(255),
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: RecipeSettings_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."RecipeSettings" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."RecipeSettings_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: RecipeShareToken; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."RecipeShareToken" (
    "Id" bigint NOT NULL,
    "RecipeId" bigint NOT NULL,
    "Token" character varying(255) NOT NULL,
    "IsPublic" boolean NOT NULL,
    "Name" character varying(255),
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint,
    "ExpirationDate" timestamp with time zone,
    "UsesLeft" integer
);


--
-- Name: RecipeShareToken_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."RecipeShareToken" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."RecipeShareToken_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: RecipeSoundness; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."RecipeSoundness" (
    "Id" bigint NOT NULL,
    "RecipeId" bigint NOT NULL,
    "Verdict" character varying(16) NOT NULL,
    "ClassKey" character varying(64),
    "ClassMatch" character varying(255),
    "Reasons" character varying(255) NOT NULL,
    "Evidence" character varying(3000) NOT NULL,
    "NotCheckable" character varying(32),
    "RuleVersion" character varying(128) NOT NULL,
    "CheckedAt" timestamp with time zone NOT NULL,
    "RunStamp" timestamp with time zone NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: RecipeSoundness_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."RecipeSoundness" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."RecipeSoundness_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: RecipeSourceEra; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."RecipeSourceEra" (
    "Id" bigint NOT NULL,
    "SourceAttribution" character varying(1023) NOT NULL,
    "PublishedYear" integer,
    "YearSource" character varying(255),
    "Era" character varying(16) NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: RecipeSourceEra_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."RecipeSourceEra" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."RecipeSourceEra_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: RecipeStep; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."RecipeStep" (
    "RecipeId" bigint NOT NULL,
    "StepNumber" integer NOT NULL,
    "StepTypeId" bigint,
    "Summary" character varying(255) NOT NULL,
    "Description" character varying(2047) NOT NULL,
    "Id" bigint DEFAULT 0 NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: RecipeSubstitution; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."RecipeSubstitution" (
    "Id" bigint NOT NULL,
    "RecipeId" bigint NOT NULL,
    "IngredientId" bigint NOT NULL,
    "SubstituteIngredientId" bigint NOT NULL,
    "Ratio" numeric(10,4) DEFAULT 1.0 NOT NULL,
    "SubstituteQuantity" numeric(10,4),
    "SubstituteMeasurementId" bigint,
    "Notes" character varying(1023),
    "CurationStatusId" bigint NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: RecipeSubstitutionStepEffect; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."RecipeSubstitutionStepEffect" (
    "Id" bigint NOT NULL,
    "RecipeSubstitutionId" bigint NOT NULL,
    "StepNumber" integer NOT NULL,
    "AlteredDescription" character varying(4095) NOT NULL,
    "NewTemperatureFahrenheit" integer,
    "DurationDeltaMinutes" integer,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: RecipeSubstitutionStepEffect_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."RecipeSubstitutionStepEffect" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."RecipeSubstitutionStepEffect_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: RecipeSubstitution_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."RecipeSubstitution" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."RecipeSubstitution_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: RecipeTag; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."RecipeTag" (
    "Id" bigint NOT NULL,
    "RecipeId" bigint NOT NULL,
    "TagId" bigint NOT NULL,
    "TagEntityId" bigint,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: RecipeTag_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."RecipeTag" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."RecipeTag_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: RecipeTimelineEvent; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."RecipeTimelineEvent" (
    "Id" bigint NOT NULL,
    "RecipeId" bigint NOT NULL,
    "ActorId" bigint NOT NULL,
    "EventTypeId" bigint NOT NULL,
    "Title" character varying(255) NOT NULL,
    "Description" character varying(2047),
    "Details" text,
    "EventDate" timestamp with time zone,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: RecipeTimelineEvent_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."RecipeTimelineEvent" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."RecipeTimelineEvent_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: RecipeTool; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."RecipeTool" (
    "Id" bigint NOT NULL,
    "RecipeId" bigint NOT NULL,
    "ToolId" bigint NOT NULL,
    "Source" character varying(100),
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: RecipeTool_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."RecipeTool" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."RecipeTool_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: RecipeVariation; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."RecipeVariation" (
    "Id" bigint NOT NULL,
    "RecipeId" bigint NOT NULL,
    "PersonId" bigint NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: RecipeVariationItem; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."RecipeVariationItem" (
    "Id" bigint NOT NULL,
    "RecipeVariationId" bigint NOT NULL,
    "IngredientId" bigint NOT NULL,
    "SubstituteIngredientId" bigint NOT NULL,
    "Quantity" numeric(10,4) NOT NULL,
    "MeasurementId" bigint,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: RecipeVariationItem_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."RecipeVariationItem" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."RecipeVariationItem_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: RecipeVariation_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."RecipeVariation" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."RecipeVariation_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: Recipe_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."Recipe" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."Recipe_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: ReprocessCandidate; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."ReprocessCandidate" (
    "Id" bigint NOT NULL,
    "RecipeId" bigint NOT NULL,
    "Reasons" integer NOT NULL,
    "RuleVersion" character varying(64) NOT NULL,
    "SourceDocumentId" bigint,
    "Tier" character varying(16) NOT NULL,
    "Priority" integer NOT NULL,
    "DetectedAt" timestamp with time zone NOT NULL,
    "Outcome" character varying(16),
    "OutcomeReason" character varying(255),
    "OutcomeAt" timestamp with time zone,
    "JournalId" bigint,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: ReprocessCandidate_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."ReprocessCandidate" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."ReprocessCandidate_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: ScrapedDocument; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."ScrapedDocument" (
    "Id" bigint NOT NULL,
    "RecipeId" bigint NOT NULL,
    "SourceUrl" character varying(2047) NOT NULL,
    "RawJsonLd" text NOT NULL,
    "FetchedAtUtc" timestamp with time zone NOT NULL,
    "Format" character varying(32) DEFAULT 'jsonld'::character varying NOT NULL,
    "ContentSha256" character varying(64),
    "Version" integer DEFAULT 1 NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: ScrapedDocument_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."ScrapedDocument" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."ScrapedDocument_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: ScrapingReport; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."ScrapingReport" (
    "Id" bigint NOT NULL,
    "UserId" text NOT NULL,
    "Status" character varying(50) NOT NULL,
    "TotalUrls" integer NOT NULL,
    "SuccessfulScrapes" integer NOT NULL,
    "FailedScrapes" integer NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CompletedDate" timestamp with time zone,
    "ErrorDetails" text,
    "ScrapedUrls" text,
    "FailedUrls" text,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: ScrapingReport_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."ScrapingReport" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."ScrapingReport_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: ScrapingSource; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."ScrapingSource" (
    "Id" bigint NOT NULL,
    "Domain" character varying(255) NOT NULL,
    "Status" integer NOT NULL,
    "Kind" character varying(16) DEFAULT 'web'::character varying NOT NULL,
    "Title" character varying(255),
    "SampleUrl" character varying(2047),
    "RequestedByPersonId" bigint,
    "ReviewedByPersonId" bigint,
    "ReviewedDate" timestamp with time zone,
    "Notes" character varying(2047),
    "LicenceKind" character varying(32),
    "LicenceStatement" character varying(2047),
    "LicenceFoundAt" character varying(2047),
    "LicenceEnteredByPersonId" bigint,
    "CheckVerdict" character varying(16),
    "CheckedAtUtc" timestamp with time zone,
    "LastCheckId" bigint,
    "LastDiscoveredUtc" timestamp with time zone,
    "ProbationUntilUtc" timestamp with time zone,
    "ProbationRecipeLimit" integer,
    "ProbationResult" character varying(1023),
    "HarvestPausedAt" timestamp with time zone,
    "HarvestPausedReason" character varying(1023),
    "HarvestPausedByPersonId" bigint,
    "RecipesWithheldAt" timestamp with time zone,
    "RecipesWithheldReason" character varying(1023),
    "RecipesWithheldByPersonId" bigint,
    "RightsClass" character varying(24),
    "RightsRuleVersion" character varying(32),
    "RightsQuote" character varying(2047),
    "RightsQuoteUrl" character varying(2047),
    "RightsCheckId" bigint,
    "RightsDerivedAtUtc" timestamp with time zone,
    "RightsRecordId" bigint,
    "RightsRefusal" character varying(2047),
    "RightsRefusalUrl" character varying(2047),
    "RightsRefusalCheckId" bigint,
    "RightsRefusalAtUtc" timestamp with time zone,
    "AiReserved" boolean DEFAULT false NOT NULL,
    "AiReservedQuote" character varying(2047),
    "AiReservedQuoteUrl" character varying(2047),
    "PermissionGrantedBy" character varying(255),
    "PermissionGrantedOn" timestamp with time zone,
    "PermissionText" character varying(2047),
    "PermissionRecordedByPersonId" bigint,
    "PermissionRecordedAtUtc" timestamp with time zone,
    "FactsOnlyApprovedAt" timestamp with time zone,
    "FactsOnlyApprovedByPersonId" bigint,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: ScrapingSource_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."ScrapingSource" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."ScrapingSource_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: SourceCandidate; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."SourceCandidate" (
    "Id" bigint NOT NULL,
    "Domain" character varying(255) NOT NULL,
    "EvidenceUrl" character varying(2047),
    "FoundVia" character varying(255),
    "Signal" character varying(32),
    "FirstSeenUtc" timestamp with time zone NOT NULL,
    "LastSeenUtc" timestamp with time zone NOT NULL,
    "TimesSeen" integer NOT NULL,
    "State" character varying(16) NOT NULL,
    "LastCheckId" bigint,
    "ScrapingSourceId" bigint,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: SourceCandidate_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."SourceCandidate" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."SourceCandidate_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: SourceCheck; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."SourceCheck" (
    "Id" bigint NOT NULL,
    "Domain" character varying(255) NOT NULL,
    "Purpose" character varying(16) NOT NULL,
    "SourceCandidateId" bigint,
    "ScrapingSourceId" bigint,
    "Mode" character varying(16),
    "JobId" character varying(64),
    "Status" character varying(16) NOT NULL,
    "StopReason" character varying(16),
    "Error" character varying(1023),
    "StartedUtc" timestamp with time zone NOT NULL,
    "FinishedUtc" timestamp with time zone,
    "ScraperVerdict" character varying(16),
    "RuleVersion" character varying(32),
    "Verdict" character varying(16),
    "Conclusive" boolean NOT NULL,
    "PolicyVersion" character varying(32),
    "ReasonsJson" jsonb,
    "ReportJson" jsonb,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: SourceCheck_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."SourceCheck" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."SourceCheck_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: SourceDiscoveryRun; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."SourceDiscoveryRun" (
    "Id" bigint NOT NULL,
    "StartedUtc" timestamp with time zone NOT NULL,
    "FinishedUtc" timestamp with time zone,
    "JobId" character varying(64),
    "Seeds" character varying(2047) NOT NULL,
    "Status" character varying(16) NOT NULL,
    "StopReason" character varying(16),
    "Error" character varying(1023),
    "Candidates" integer NOT NULL,
    "Leads" integer NOT NULL,
    "SeedsVisited" character varying(2047),
    "SeedsNotVisited" character varying(2047),
    "SeedsRefused" character varying(2047),
    "PagesFetched" integer NOT NULL,
    "ExcludeSent" integer DEFAULT 0 NOT NULL,
    "ExcludeLeftOut" integer DEFAULT 0 NOT NULL,
    "ExcludeCursorSince" timestamp with time zone,
    "ExcludeCursorHost" character varying(253),
    "SeedsExcluded" character varying(2047),
    "CandidatesExcluded" integer DEFAULT 0 NOT NULL,
    "CandidatesExcludedJson" jsonb,
    "ExcludeNote" character varying(1023),
    "RefusingHosts" integer DEFAULT 0 NOT NULL,
    "RefusingHostsJson" jsonb,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: SourceDiscoveryRun_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."SourceDiscoveryRun" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."SourceDiscoveryRun_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: SourceRefusingHost; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."SourceRefusingHost" (
    "Id" bigint NOT NULL,
    "Host" character varying(253) NOT NULL,
    "FirstRefusedUtc" timestamp with time zone NOT NULL,
    "LastRefusedUtc" timestamp with time zone NOT NULL,
    "TimesRefused" integer NOT NULL,
    "LastUrl" character varying(2047),
    "LastHttpStatus" integer,
    "LastBotChallenge" boolean DEFAULT false NOT NULL,
    "LastRunId" bigint,
    "ReleasedAtUtc" timestamp with time zone,
    "ReleasedByPersonId" bigint,
    "ReleasedNote" character varying(1023),
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: SourceRefusingHost_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."SourceRefusingHost" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."SourceRefusingHost_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: SourceRightsRecord; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."SourceRightsRecord" (
    "Id" bigint NOT NULL,
    "Host" character varying(253) NOT NULL,
    "RightsClass" character varying(24) NOT NULL,
    "Quote" character varying(1023) NOT NULL,
    "QuoteUrl" character varying(2047) NOT NULL,
    "ReadOn" timestamp with time zone NOT NULL,
    "RecordedByPersonId" bigint NOT NULL,
    "RecordedAtUtc" timestamp with time zone NOT NULL,
    "WithdrawnAtUtc" timestamp with time zone,
    "WithdrawnByPersonId" bigint,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: SourceRightsRecord_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."SourceRightsRecord" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."SourceRightsRecord_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: Tag; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."Tag" (
    "Id" bigint NOT NULL,
    "Name" character varying(100) NOT NULL,
    "Description" character varying(500),
    "Color" text,
    "Icon" text,
    "CurationStatusId" bigint NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: Tag_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."Tag" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."Tag_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: WordingLexicon; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe."WordingLexicon" (
    "Id" bigint NOT NULL,
    "Term" character varying(128) NOT NULL,
    "Means" character varying(255) NOT NULL,
    "Source" character varying(255) NOT NULL,
    "Batch" character varying(128) NOT NULL,
    "Note" character varying(1023),
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: WordingLexicon_Id_seq; Type: SEQUENCE; Schema: recipe; Owner: -
--

ALTER TABLE recipe."WordingLexicon" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME recipe."WordingLexicon_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: recipe_type_index; Type: TABLE; Schema: recipe; Owner: -
--

CREATE TABLE recipe.recipe_type_index (
    "RecipeId" bigint NOT NULL,
    "RecipeTypeId" bigint NOT NULL
);


--
-- Name: Group; Type: TABLE; Schema: reference; Owner: -
--

CREATE TABLE reference."Group" (
    "Id" bigint NOT NULL,
    "Name" text NOT NULL,
    "Description" text,
    "Slug" character varying(255),
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: Group_Id_seq; Type: SEQUENCE; Schema: reference; Owner: -
--

ALTER TABLE reference."Group" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME reference."Group_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: Reference; Type: TABLE; Schema: reference; Owner: -
--

CREATE TABLE reference."Reference" (
    "Id" bigint NOT NULL,
    "Name" text NOT NULL,
    "Description" text,
    "RestrictionKind" character varying(32),
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: ReferenceIndex; Type: TABLE; Schema: reference; Owner: -
--

CREATE TABLE reference."ReferenceIndex" (
    "ReferenceId" bigint NOT NULL,
    "GroupId" bigint NOT NULL
);


--
-- Name: ReferenceGroupView; Type: VIEW; Schema: reference; Owner: -
--

CREATE VIEW reference."ReferenceGroupView" AS
 SELECT ref."Id" AS "ReferenceId",
    ref."Name" AS "ReferenceName",
    ref."Description" AS "ReferenceDescription",
    grp."Id" AS "GroupId",
    grp."Name" AS "GroupName",
    grp."Description" AS "GroupDescription"
   FROM ((reference."Reference" ref
     JOIN reference."ReferenceIndex" idx ON ((ref."Id" = idx."ReferenceId")))
     JOIN reference."Group" grp ON ((grp."Id" = idx."GroupId")));


--
-- Name: Reference_Id_seq; Type: SEQUENCE; Schema: reference; Owner: -
--

ALTER TABLE reference."Reference" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME reference."Reference_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: RetailPackaging; Type: TABLE; Schema: reference; Owner: -
--

CREATE TABLE reference."RetailPackaging" (
    "Id" bigint NOT NULL,
    "IngredientPattern" character varying(200) NOT NULL,
    "PackageName" character varying(50) NOT NULL,
    "PackageSize" numeric(10,2) NOT NULL,
    "PackageSizeUnit" character varying(20) NOT NULL,
    "SizeCategory" character varying(20) NOT NULL,
    "SizeInBaseUnits" numeric(12,4) NOT NULL,
    "IsDefault" boolean NOT NULL,
    "Source" character varying(50) NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: RetailPackaging_Id_seq; Type: SEQUENCE; Schema: reference; Owner: -
--

ALTER TABLE reference."RetailPackaging" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME reference."RetailPackaging_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: GroceryConnection; Type: TABLE; Schema: shopping; Owner: -
--

CREATE TABLE shopping."GroceryConnection" (
    "Id" bigint NOT NULL,
    "PersonId" bigint NOT NULL,
    "Provider" character varying(64) NOT NULL,
    "AccessToken" text NOT NULL,
    "RefreshToken" text,
    "ExpiresAtUtc" timestamp with time zone,
    "LocationId" character varying(64),
    "LocationName" character varying(255),
    "PendingState" text,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: GroceryConnection_Id_seq; Type: SEQUENCE; Schema: shopping; Owner: -
--

ALTER TABLE shopping."GroceryConnection" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME shopping."GroceryConnection_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: HouseholdShoppingCheck; Type: TABLE; Schema: shopping; Owner: -
--

CREATE TABLE shopping."HouseholdShoppingCheck" (
    "Id" bigint NOT NULL,
    "HouseholdId" bigint NOT NULL,
    "ItemKey" character varying(64) NOT NULL,
    "Checked" boolean DEFAULT false NOT NULL,
    "CheckedDate" timestamp with time zone,
    "CheckedByPersonId" bigint,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: HouseholdShoppingCheck_Id_seq; Type: SEQUENCE; Schema: shopping; Owner: -
--

ALTER TABLE shopping."HouseholdShoppingCheck" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME shopping."HouseholdShoppingCheck_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: HouseholdShoppingItem; Type: TABLE; Schema: shopping; Owner: -
--

CREATE TABLE shopping."HouseholdShoppingItem" (
    "Id" bigint NOT NULL,
    "HouseholdId" bigint NOT NULL,
    "Name" character varying(255) NOT NULL,
    "IngredientId" bigint,
    "Quantity" numeric(18,4),
    "Unit" character varying(32),
    "Checked" boolean DEFAULT false NOT NULL,
    "CheckedDate" timestamp with time zone,
    "CheckedByPersonId" bigint,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: HouseholdShoppingItem_Id_seq; Type: SEQUENCE; Schema: shopping; Owner: -
--

ALTER TABLE shopping."HouseholdShoppingItem" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME shopping."HouseholdShoppingItem_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: PantryItem; Type: TABLE; Schema: shopping; Owner: -
--

CREATE TABLE shopping."PantryItem" (
    "Id" bigint NOT NULL,
    "HouseholdId" bigint,
    "PlanId" bigint NOT NULL,
    "ShoppingTripId" bigint,
    "IngredientId" bigint NOT NULL,
    "Quantity" numeric(18,4) NOT NULL,
    "MeasurementId" bigint NOT NULL,
    "ItemStatusTypeId" bigint NOT NULL,
    "AcquisitionDate" date NOT NULL,
    "ExpectedExpirationDate" date,
    "SourceLocation" character varying(255),
    "Notes" character varying(2047),
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: PantryItem_Id_seq; Type: SEQUENCE; Schema: shopping; Owner: -
--

ALTER TABLE shopping."PantryItem" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME shopping."PantryItem_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: ShoppingList; Type: TABLE; Schema: shopping; Owner: -
--

CREATE TABLE shopping."ShoppingList" (
    "Id" bigint NOT NULL,
    "Name" character varying(255) NOT NULL,
    "Description" character varying(2047),
    "AuthorId" bigint NOT NULL,
    "HouseholdId" bigint,
    "ShoppingListGroupId" bigint,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: ShoppingListCategory; Type: TABLE; Schema: shopping; Owner: -
--

CREATE TABLE shopping."ShoppingListCategory" (
    "Id" bigint NOT NULL,
    "Name" character varying(255) NOT NULL,
    "Description" character varying(2047),
    "HouseholdId" bigint NOT NULL,
    "SortOrder" integer NOT NULL,
    "Color" text,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: ShoppingListCategory_Id_seq; Type: SEQUENCE; Schema: shopping; Owner: -
--

ALTER TABLE shopping."ShoppingListCategory" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME shopping."ShoppingListCategory_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: ShoppingListGenerationHistory; Type: TABLE; Schema: shopping; Owner: -
--

CREATE TABLE shopping."ShoppingListGenerationHistory" (
    "Id" bigint NOT NULL,
    "ShoppingListId" bigint NOT NULL,
    "GeneratedDate" timestamp with time zone NOT NULL,
    "GenerationMethod" character varying(50) NOT NULL,
    "RecipeCount" integer NOT NULL,
    "ItemCount" integer NOT NULL,
    "EstimatedCost" numeric(10,2),
    "OptimizationApplied" boolean NOT NULL,
    "OptimizationDetails" text,
    "GeneratedItems" text,
    "ExcludedItems" text,
    "SubstitutionsApplied" text,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: ShoppingListGenerationHistory_Id_seq; Type: SEQUENCE; Schema: shopping; Owner: -
--

ALTER TABLE shopping."ShoppingListGenerationHistory" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME shopping."ShoppingListGenerationHistory_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: ShoppingListGroup; Type: TABLE; Schema: shopping; Owner: -
--

CREATE TABLE shopping."ShoppingListGroup" (
    "Id" bigint NOT NULL,
    "Name" character varying(255) NOT NULL,
    "Description" character varying(2047),
    "Slug" character varying(255),
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: ShoppingListGroup_Id_seq; Type: SEQUENCE; Schema: shopping; Owner: -
--

ALTER TABLE shopping."ShoppingListGroup" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME shopping."ShoppingListGroup_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: ShoppingListItem; Type: TABLE; Schema: shopping; Owner: -
--

CREATE TABLE shopping."ShoppingListItem" (
    "Id" bigint NOT NULL,
    "ShoppingListId" bigint NOT NULL,
    "Name" character varying(511) NOT NULL,
    "Note" text,
    "Quantity" numeric(18,4),
    "MeasurementId" bigint,
    "IngredientId" bigint,
    "RecipeId" bigint,
    "IsChecked" boolean NOT NULL,
    "CategoryId" bigint,
    "Position" integer,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: ShoppingListItem_Id_seq; Type: SEQUENCE; Schema: shopping; Owner: -
--

ALTER TABLE shopping."ShoppingListItem" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME shopping."ShoppingListItem_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: ShoppingListLabel; Type: TABLE; Schema: shopping; Owner: -
--

CREATE TABLE shopping."ShoppingListLabel" (
    "Id" bigint NOT NULL,
    "ShoppingListId" bigint NOT NULL,
    "LabelId" bigint NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: ShoppingListLabel_Id_seq; Type: SEQUENCE; Schema: shopping; Owner: -
--

ALTER TABLE shopping."ShoppingListLabel" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME shopping."ShoppingListLabel_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: ShoppingListShares; Type: TABLE; Schema: shopping; Owner: -
--

CREATE TABLE shopping."ShoppingListShares" (
    "Id" bigint NOT NULL,
    "ShoppingListId" bigint NOT NULL,
    "PersonId" bigint NOT NULL,
    "SharedDate" timestamp with time zone NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: ShoppingListShares_Id_seq; Type: SEQUENCE; Schema: shopping; Owner: -
--

ALTER TABLE shopping."ShoppingListShares" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME shopping."ShoppingListShares_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: ShoppingList_Id_seq; Type: SEQUENCE; Schema: shopping; Owner: -
--

ALTER TABLE shopping."ShoppingList" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME shopping."ShoppingList_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: ShoppingPreference; Type: TABLE; Schema: shopping; Owner: -
--

CREATE TABLE shopping."ShoppingPreference" (
    "Id" bigint NOT NULL,
    "PersonId" bigint NOT NULL,
    "AutoGenerateShoppingList" boolean NOT NULL,
    "IncludePantryItems" boolean NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: ShoppingPreference_Id_seq; Type: SEQUENCE; Schema: shopping; Owner: -
--

ALTER TABLE shopping."ShoppingPreference" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME shopping."ShoppingPreference_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: ShoppingTrip; Type: TABLE; Schema: shopping; Owner: -
--

CREATE TABLE shopping."ShoppingTrip" (
    "Id" bigint NOT NULL,
    "Name" character varying(255) NOT NULL,
    "PlannedDate" date NOT NULL,
    "ActualDate" date,
    "PersonId" bigint NOT NULL,
    "StatusId" bigint,
    "CreatedDate" timestamp with time zone NOT NULL,
    "CreatedByPersonId" bigint,
    "LastModifiedDate" timestamp with time zone,
    "LastModifiedByPersonId" bigint,
    "IsDeleted" boolean DEFAULT false NOT NULL,
    "DeletedAt" timestamp with time zone,
    "DeletedByPersonId" bigint
);


--
-- Name: ShoppingTrip_Id_seq; Type: SEQUENCE; Schema: shopping; Owner: -
--

ALTER TABLE shopping."ShoppingTrip" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME shopping."ShoppingTrip_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: shopping_trip_meal_index; Type: TABLE; Schema: shopping; Owner: -
--

CREATE TABLE shopping.shopping_trip_meal_index (
    "ShoppingTripId" bigint NOT NULL,
    "MealId" bigint NOT NULL
);


--
-- Name: AuditLogEntry PK_AuditLogEntry; Type: CONSTRAINT; Schema: audit; Owner: -
--

ALTER TABLE ONLY audit."AuditLogEntry"
    ADD CONSTRAINT "PK_AuditLogEntry" PRIMARY KEY ("Id");


--
-- Name: AspNetRoleClaims PK_AspNetRoleClaims; Type: CONSTRAINT; Schema: auth; Owner: -
--

ALTER TABLE ONLY auth."AspNetRoleClaims"
    ADD CONSTRAINT "PK_AspNetRoleClaims" PRIMARY KEY ("Id");


--
-- Name: AspNetRoles PK_AspNetRoles; Type: CONSTRAINT; Schema: auth; Owner: -
--

ALTER TABLE ONLY auth."AspNetRoles"
    ADD CONSTRAINT "PK_AspNetRoles" PRIMARY KEY ("Id");


--
-- Name: AspNetUserClaims PK_AspNetUserClaims; Type: CONSTRAINT; Schema: auth; Owner: -
--

ALTER TABLE ONLY auth."AspNetUserClaims"
    ADD CONSTRAINT "PK_AspNetUserClaims" PRIMARY KEY ("Id");


--
-- Name: AspNetUserLogins PK_AspNetUserLogins; Type: CONSTRAINT; Schema: auth; Owner: -
--

ALTER TABLE ONLY auth."AspNetUserLogins"
    ADD CONSTRAINT "PK_AspNetUserLogins" PRIMARY KEY ("LoginProvider", "ProviderKey");


--
-- Name: AspNetUserRoles PK_AspNetUserRoles; Type: CONSTRAINT; Schema: auth; Owner: -
--

ALTER TABLE ONLY auth."AspNetUserRoles"
    ADD CONSTRAINT "PK_AspNetUserRoles" PRIMARY KEY ("UserId", "RoleId");


--
-- Name: AspNetUserTokens PK_AspNetUserTokens; Type: CONSTRAINT; Schema: auth; Owner: -
--

ALTER TABLE ONLY auth."AspNetUserTokens"
    ADD CONSTRAINT "PK_AspNetUserTokens" PRIMARY KEY ("UserId", "LoginProvider", "Name");


--
-- Name: AspNetUsers PK_AspNetUsers; Type: CONSTRAINT; Schema: auth; Owner: -
--

ALTER TABLE ONLY auth."AspNetUsers"
    ADD CONSTRAINT "PK_AspNetUsers" PRIMARY KEY ("Id");


--
-- Name: DataProtectionKeys PK_DataProtectionKeys; Type: CONSTRAINT; Schema: auth; Owner: -
--

ALTER TABLE ONLY auth."DataProtectionKeys"
    ADD CONSTRAINT "PK_DataProtectionKeys" PRIMARY KEY ("Id");


--
-- Name: HouseholdEntityPersonEntity PK_HouseholdEntityPersonEntity; Type: CONSTRAINT; Schema: auth; Owner: -
--

ALTER TABLE ONLY auth."HouseholdEntityPersonEntity"
    ADD CONSTRAINT "PK_HouseholdEntityPersonEntity" PRIMARY KEY ("HouseholdEntityId", "MembersId");


--
-- Name: HouseholdEntityRecipeEntity PK_HouseholdEntityRecipeEntity; Type: CONSTRAINT; Schema: auth; Owner: -
--

ALTER TABLE ONLY auth."HouseholdEntityRecipeEntity"
    ADD CONSTRAINT "PK_HouseholdEntityRecipeEntity" PRIMARY KEY ("HouseholdEntityId", "MadeRecipesId");


--
-- Name: OpenIddictApplications PK_OpenIddictApplications; Type: CONSTRAINT; Schema: auth; Owner: -
--

ALTER TABLE ONLY auth."OpenIddictApplications"
    ADD CONSTRAINT "PK_OpenIddictApplications" PRIMARY KEY ("Id");


--
-- Name: OpenIddictAuthorizations PK_OpenIddictAuthorizations; Type: CONSTRAINT; Schema: auth; Owner: -
--

ALTER TABLE ONLY auth."OpenIddictAuthorizations"
    ADD CONSTRAINT "PK_OpenIddictAuthorizations" PRIMARY KEY ("Id");


--
-- Name: OpenIddictScopes PK_OpenIddictScopes; Type: CONSTRAINT; Schema: auth; Owner: -
--

ALTER TABLE ONLY auth."OpenIddictScopes"
    ADD CONSTRAINT "PK_OpenIddictScopes" PRIMARY KEY ("Id");


--
-- Name: OpenIddictTokens PK_OpenIddictTokens; Type: CONSTRAINT; Schema: auth; Owner: -
--

ALTER TABLE ONLY auth."OpenIddictTokens"
    ADD CONSTRAINT "PK_OpenIddictTokens" PRIMARY KEY ("Id");


--
-- Name: PlatformFeature PK_PlatformFeature; Type: CONSTRAINT; Schema: auth; Owner: -
--

ALTER TABLE ONLY auth."PlatformFeature"
    ADD CONSTRAINT "PK_PlatformFeature" PRIMARY KEY ("Id");


--
-- Name: Message PK_Message; Type: CONSTRAINT; Schema: communication; Owner: -
--

ALTER TABLE ONLY communication."Message"
    ADD CONSTRAINT "PK_Message" PRIMARY KEY ("Id");


--
-- Name: MessageThread PK_MessageThread; Type: CONSTRAINT; Schema: communication; Owner: -
--

ALTER TABLE ONLY communication."MessageThread"
    ADD CONSTRAINT "PK_MessageThread" PRIMARY KEY ("Id");


--
-- Name: MessageThreadParticipant PK_MessageThreadParticipant; Type: CONSTRAINT; Schema: communication; Owner: -
--

ALTER TABLE ONLY communication."MessageThreadParticipant"
    ADD CONSTRAINT "PK_MessageThreadParticipant" PRIMARY KEY ("MessageThreadId", "PersonId");


--
-- Name: CurationFeedback PK_CurationFeedback; Type: CONSTRAINT; Schema: curation; Owner: -
--

ALTER TABLE ONLY curation."CurationFeedback"
    ADD CONSTRAINT "PK_CurationFeedback" PRIMARY KEY ("Id");


--
-- Name: FoodCatalogProposal PK_FoodCatalogProposal; Type: CONSTRAINT; Schema: curation; Owner: -
--

ALTER TABLE ONLY curation."FoodCatalogProposal"
    ADD CONSTRAINT "PK_FoodCatalogProposal" PRIMARY KEY ("Id");


--
-- Name: LaneDecision PK_LaneDecision; Type: CONSTRAINT; Schema: curation; Owner: -
--

ALTER TABLE ONLY curation."LaneDecision"
    ADD CONSTRAINT "PK_LaneDecision" PRIMARY KEY ("Id");


--
-- Name: LaneState PK_LaneState; Type: CONSTRAINT; Schema: curation; Owner: -
--

ALTER TABLE ONLY curation."LaneState"
    ADD CONSTRAINT "PK_LaneState" PRIMARY KEY ("Id");


--
-- Name: Measurement PK_Measurement; Type: CONSTRAINT; Schema: measurement; Owner: -
--

ALTER TABLE ONLY measurement."Measurement"
    ADD CONSTRAINT "PK_Measurement" PRIMARY KEY ("Id");


--
-- Name: MeasurementCategory PK_MeasurementCategory; Type: CONSTRAINT; Schema: measurement; Owner: -
--

ALTER TABLE ONLY measurement."MeasurementCategory"
    ADD CONSTRAINT "PK_MeasurementCategory" PRIMARY KEY ("Id");


--
-- Name: MeasurementConversion PK_MeasurementConversion; Type: CONSTRAINT; Schema: measurement; Owner: -
--

ALTER TABLE ONLY measurement."MeasurementConversion"
    ADD CONSTRAINT "PK_MeasurementConversion" PRIMARY KEY ("Id");


--
-- Name: IngredientContainerSize PK_IngredientContainerSize; Type: CONSTRAINT; Schema: nutrient; Owner: -
--

ALTER TABLE ONLY nutrient."IngredientContainerSize"
    ADD CONSTRAINT "PK_IngredientContainerSize" PRIMARY KEY ("Id");


--
-- Name: IngredientNutrient PK_IngredientNutrient; Type: CONSTRAINT; Schema: nutrient; Owner: -
--

ALTER TABLE ONLY nutrient."IngredientNutrient"
    ADD CONSTRAINT "PK_IngredientNutrient" PRIMARY KEY ("Id");


--
-- Name: Nutrient PK_Nutrient; Type: CONSTRAINT; Schema: nutrient; Owner: -
--

ALTER TABLE ONLY nutrient."Nutrient"
    ADD CONSTRAINT "PK_Nutrient" PRIMARY KEY ("Id");


--
-- Name: NutrientGuideline PK_NutrientGuideline; Type: CONSTRAINT; Schema: nutrient; Owner: -
--

ALTER TABLE ONLY nutrient."NutrientGuideline"
    ADD CONSTRAINT "PK_NutrientGuideline" PRIMARY KEY ("Id");


--
-- Name: ApiToken PK_ApiToken; Type: CONSTRAINT; Schema: person; Owner: -
--

ALTER TABLE ONLY person."ApiToken"
    ADD CONSTRAINT "PK_ApiToken" PRIMARY KEY ("Id");


--
-- Name: Invitation PK_Invitation; Type: CONSTRAINT; Schema: person; Owner: -
--

ALTER TABLE ONLY person."Invitation"
    ADD CONSTRAINT "PK_Invitation" PRIMARY KEY ("Id");


--
-- Name: Person PK_Person; Type: CONSTRAINT; Schema: person; Owner: -
--

ALTER TABLE ONLY person."Person"
    ADD CONSTRAINT "PK_Person" PRIMARY KEY ("Id");


--
-- Name: PersonAttribute PK_PersonAttribute; Type: CONSTRAINT; Schema: person; Owner: -
--

ALTER TABLE ONLY person."PersonAttribute"
    ADD CONSTRAINT "PK_PersonAttribute" PRIMARY KEY ("Id");


--
-- Name: DietFoodFact PK_DietFoodFact; Type: CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."DietFoodFact"
    ADD CONSTRAINT "PK_DietFoodFact" PRIMARY KEY ("SetId", "IngredientId");


--
-- Name: DietFoodState PK_DietFoodState; Type: CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."DietFoodState"
    ADD CONSTRAINT "PK_DietFoodState" PRIMARY KEY ("BuildId", "IngredientId");


--
-- Name: DietGateBuild PK_DietGateBuild; Type: CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."DietGateBuild"
    ADD CONSTRAINT "PK_DietGateBuild" PRIMARY KEY ("Id");


--
-- Name: DietGateSet PK_DietGateSet; Type: CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."DietGateSet"
    ADD CONSTRAINT "PK_DietGateSet" PRIMARY KEY ("Id");


--
-- Name: DietGateWrite PK_DietGateWrite; Type: CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."DietGateWrite"
    ADD CONSTRAINT "PK_DietGateWrite" PRIMARY KEY ("Id");


--
-- Name: DietRecipeFlag PK_DietRecipeFlag; Type: CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."DietRecipeFlag"
    ADD CONSTRAINT "PK_DietRecipeFlag" PRIMARY KEY ("SetId", "RecipeId");


--
-- Name: DietRecipeState PK_DietRecipeState; Type: CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."DietRecipeState"
    ADD CONSTRAINT "PK_DietRecipeState" PRIMARY KEY ("BuildId", "RecipeId");


--
-- Name: EnrollmentEvent PK_EnrollmentEvent; Type: CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."EnrollmentEvent"
    ADD CONSTRAINT "PK_EnrollmentEvent" PRIMARY KEY ("Id");


--
-- Name: FoodGroupRule PK_FoodGroupRule; Type: CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."FoodGroupRule"
    ADD CONSTRAINT "PK_FoodGroupRule" PRIMARY KEY ("Id");


--
-- Name: Goal PK_Goal; Type: CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."Goal"
    ADD CONSTRAINT "PK_Goal" PRIMARY KEY ("Id");


--
-- Name: GoalItem PK_GoalItem; Type: CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."GoalItem"
    ADD CONSTRAINT "PK_GoalItem" PRIMARY KEY ("Id");


--
-- Name: Household PK_Household; Type: CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."Household"
    ADD CONSTRAINT "PK_Household" PRIMARY KEY ("Id");


--
-- Name: HouseholdCookbook PK_HouseholdCookbook; Type: CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."HouseholdCookbook"
    ADD CONSTRAINT "PK_HouseholdCookbook" PRIMARY KEY ("Id");


--
-- Name: HouseholdCookbookRecipe PK_HouseholdCookbookRecipe; Type: CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."HouseholdCookbookRecipe"
    ADD CONSTRAINT "PK_HouseholdCookbookRecipe" PRIMARY KEY ("Id");


--
-- Name: HouseholdEntityPlanEntity PK_HouseholdEntityPlanEntity; Type: CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."HouseholdEntityPlanEntity"
    ADD CONSTRAINT "PK_HouseholdEntityPlanEntity" PRIMARY KEY ("HouseholdEntityId", "PlansId");


--
-- Name: HouseholdEventNotifier PK_HouseholdEventNotifier; Type: CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."HouseholdEventNotifier"
    ADD CONSTRAINT "PK_HouseholdEventNotifier" PRIMARY KEY ("Id");


--
-- Name: HouseholdGroup PK_HouseholdGroup; Type: CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."HouseholdGroup"
    ADD CONSTRAINT "PK_HouseholdGroup" PRIMARY KEY ("Id");


--
-- Name: HouseholdIngredient PK_HouseholdIngredient; Type: CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."HouseholdIngredient"
    ADD CONSTRAINT "PK_HouseholdIngredient" PRIMARY KEY ("Id");


--
-- Name: HouseholdInviteToken PK_HouseholdInviteToken; Type: CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."HouseholdInviteToken"
    ADD CONSTRAINT "PK_HouseholdInviteToken" PRIMARY KEY ("Id");


--
-- Name: HouseholdMember PK_HouseholdMember; Type: CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."HouseholdMember"
    ADD CONSTRAINT "PK_HouseholdMember" PRIMARY KEY ("Id");


--
-- Name: HouseholdPreference PK_HouseholdPreference; Type: CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."HouseholdPreference"
    ADD CONSTRAINT "PK_HouseholdPreference" PRIMARY KEY ("Id");


--
-- Name: HouseholdRecipe PK_HouseholdRecipe; Type: CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."HouseholdRecipe"
    ADD CONSTRAINT "PK_HouseholdRecipe" PRIMARY KEY ("Id");


--
-- Name: HouseholdRecipeAction PK_HouseholdRecipeAction; Type: CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."HouseholdRecipeAction"
    ADD CONSTRAINT "PK_HouseholdRecipeAction" PRIMARY KEY ("Id");


--
-- Name: HouseholdTool PK_HouseholdTool; Type: CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."HouseholdTool"
    ADD CONSTRAINT "PK_HouseholdTool" PRIMARY KEY ("Id");


--
-- Name: HouseholdWebhook PK_HouseholdWebhook; Type: CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."HouseholdWebhook"
    ADD CONSTRAINT "PK_HouseholdWebhook" PRIMARY KEY ("Id");


--
-- Name: MacroGoal PK_MacroGoal; Type: CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."MacroGoal"
    ADD CONSTRAINT "PK_MacroGoal" PRIMARY KEY ("Id");


--
-- Name: Meal PK_Meal; Type: CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."Meal"
    ADD CONSTRAINT "PK_Meal" PRIMARY KEY ("Id");


--
-- Name: MealPlan PK_MealPlan; Type: CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."MealPlan"
    ADD CONSTRAINT "PK_MealPlan" PRIMARY KEY ("Id");


--
-- Name: MealPlanExclusion PK_MealPlanExclusion; Type: CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."MealPlanExclusion"
    ADD CONSTRAINT "PK_MealPlanExclusion" PRIMARY KEY ("Id");


--
-- Name: MealPlanRule PK_MealPlanRule; Type: CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."MealPlanRule"
    ADD CONSTRAINT "PK_MealPlanRule" PRIMARY KEY ("Id");


--
-- Name: MemberPolicy PK_MemberPolicy; Type: CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."MemberPolicy"
    ADD CONSTRAINT "PK_MemberPolicy" PRIMARY KEY ("Id");


--
-- Name: Plan PK_Plan; Type: CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."Plan"
    ADD CONSTRAINT "PK_Plan" PRIMARY KEY ("Id");


--
-- Name: PlanParticipant PK_PlanParticipant; Type: CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."PlanParticipant"
    ADD CONSTRAINT "PK_PlanParticipant" PRIMARY KEY ("PlanId", "PersonId");


--
-- Name: PolicyContractVersion PK_PolicyContractVersion; Type: CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."PolicyContractVersion"
    ADD CONSTRAINT "PK_PolicyContractVersion" PRIMARY KEY ("Id");


--
-- Name: RecipeDietJudgedHold PK_RecipeDietJudgedHold; Type: CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."RecipeDietJudgedHold"
    ADD CONSTRAINT "PK_RecipeDietJudgedHold" PRIMARY KEY ("Id");


--
-- Name: RecipeDietReading PK_RecipeDietReading; Type: CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."RecipeDietReading"
    ADD CONSTRAINT "PK_RecipeDietReading" PRIMARY KEY ("RecipeId", "Model");


--
-- Name: RecipeDietThirdReading PK_RecipeDietThirdReading; Type: CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."RecipeDietThirdReading"
    ADD CONSTRAINT "PK_RecipeDietThirdReading" PRIMARY KEY ("Id");


--
-- Name: Restriction PK_Restriction; Type: CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."Restriction"
    ADD CONSTRAINT "PK_Restriction" PRIMARY KEY ("Id");


--
-- Name: RestrictionCriterion PK_RestrictionCriterion; Type: CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."RestrictionCriterion"
    ADD CONSTRAINT "PK_RestrictionCriterion" PRIMARY KEY ("Id");


--
-- Name: meal_recipe_index PK_meal_recipe_index; Type: CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan.meal_recipe_index
    ADD CONSTRAINT "PK_meal_recipe_index" PRIMARY KEY ("MealId", "RecipeId");


--
-- Name: DataProcessingLog PK_DataProcessingLog; Type: CONSTRAINT; Schema: privacy; Owner: -
--

ALTER TABLE ONLY privacy."DataProcessingLog"
    ADD CONSTRAINT "PK_DataProcessingLog" PRIMARY KEY ("Id");


--
-- Name: PrivacyRequest PK_PrivacyRequest; Type: CONSTRAINT; Schema: privacy; Owner: -
--

ALTER TABLE ONLY privacy."PrivacyRequest"
    ADD CONSTRAINT "PK_PrivacyRequest" PRIMARY KEY ("Id");


--
-- Name: UserConsent PK_UserConsent; Type: CONSTRAINT; Schema: privacy; Owner: -
--

ALTER TABLE ONLY privacy."UserConsent"
    ADD CONSTRAINT "PK_UserConsent" PRIMARY KEY ("Id");


--
-- Name: Audience PK_Audience; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."Audience"
    ADD CONSTRAINT "PK_Audience" PRIMARY KEY ("Id");


--
-- Name: AudienceMember PK_AudienceMember; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."AudienceMember"
    ADD CONSTRAINT "PK_AudienceMember" PRIMARY KEY ("Id");


--
-- Name: Category PK_Category; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."Category"
    ADD CONSTRAINT "PK_Category" PRIMARY KEY ("Id");


--
-- Name: DishGroup PK_DishGroup; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."DishGroup"
    ADD CONSTRAINT "PK_DishGroup" PRIMARY KEY ("Id");


--
-- Name: Ingredient PK_Ingredient; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."Ingredient"
    ADD CONSTRAINT "PK_Ingredient" PRIMARY KEY ("Id");


--
-- Name: IngredientAlias PK_IngredientAlias; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."IngredientAlias"
    ADD CONSTRAINT "PK_IngredientAlias" PRIMARY KEY ("IngredientId", "AliasName");


--
-- Name: IngredientComponent PK_IngredientComponent; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."IngredientComponent"
    ADD CONSTRAINT "PK_IngredientComponent" PRIMARY KEY ("Id");


--
-- Name: IngredientContents PK_IngredientContents; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."IngredientContents"
    ADD CONSTRAINT "PK_IngredientContents" PRIMARY KEY ("Id");


--
-- Name: IngredientDietFreeze PK_IngredientDietFreeze; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."IngredientDietFreeze"
    ADD CONSTRAINT "PK_IngredientDietFreeze" PRIMARY KEY ("Id");


--
-- Name: IngredientExtras PK_IngredientExtras; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."IngredientExtras"
    ADD CONSTRAINT "PK_IngredientExtras" PRIMARY KEY ("Id");


--
-- Name: IngredientSubstitution PK_IngredientSubstitution; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."IngredientSubstitution"
    ADD CONSTRAINT "PK_IngredientSubstitution" PRIMARY KEY ("Id");


--
-- Name: IngredientVerification PK_IngredientVerification; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."IngredientVerification"
    ADD CONSTRAINT "PK_IngredientVerification" PRIMARY KEY ("Id");


--
-- Name: IngredientWording PK_IngredientWording; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."IngredientWording"
    ADD CONSTRAINT "PK_IngredientWording" PRIMARY KEY ("Id");


--
-- Name: IngredientWordingRejection PK_IngredientWordingRejection; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."IngredientWordingRejection"
    ADD CONSTRAINT "PK_IngredientWordingRejection" PRIMARY KEY ("Id");


--
-- Name: KitchenToolSuggestion PK_KitchenToolSuggestion; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."KitchenToolSuggestion"
    ADD CONSTRAINT "PK_KitchenToolSuggestion" PRIMARY KEY ("Id");


--
-- Name: KitchenToolSuggestionRecipe PK_KitchenToolSuggestionRecipe; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."KitchenToolSuggestionRecipe"
    ADD CONSTRAINT "PK_KitchenToolSuggestionRecipe" PRIMARY KEY ("Id");


--
-- Name: LineGuardHold PK_LineGuardHold; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."LineGuardHold"
    ADD CONSTRAINT "PK_LineGuardHold" PRIMARY KEY ("Id");


--
-- Name: ProseStockPhrase PK_ProseStockPhrase; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."ProseStockPhrase"
    ADD CONSTRAINT "PK_ProseStockPhrase" PRIMARY KEY ("Version", "Hash");


--
-- Name: Recipe PK_Recipe; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."Recipe"
    ADD CONSTRAINT "PK_Recipe" PRIMARY KEY ("Id");


--
-- Name: RecipeAsset PK_RecipeAsset; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeAsset"
    ADD CONSTRAINT "PK_RecipeAsset" PRIMARY KEY ("Id");


--
-- Name: RecipeAudience PK_RecipeAudience; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeAudience"
    ADD CONSTRAINT "PK_RecipeAudience" PRIMARY KEY ("Id");


--
-- Name: RecipeAugmentation PK_RecipeAugmentation; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeAugmentation"
    ADD CONSTRAINT "PK_RecipeAugmentation" PRIMARY KEY ("Id");


--
-- Name: RecipeBulkOperationProgress PK_RecipeBulkOperationProgress; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeBulkOperationProgress"
    ADD CONSTRAINT "PK_RecipeBulkOperationProgress" PRIMARY KEY ("Id");


--
-- Name: RecipeCategory PK_RecipeCategory; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeCategory"
    ADD CONSTRAINT "PK_RecipeCategory" PRIMARY KEY ("Id");


--
-- Name: RecipeComment PK_RecipeComment; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeComment"
    ADD CONSTRAINT "PK_RecipeComment" PRIMARY KEY ("Id");


--
-- Name: RecipeImageCandidate PK_RecipeImageCandidate; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeImageCandidate"
    ADD CONSTRAINT "PK_RecipeImageCandidate" PRIMARY KEY ("Id");


--
-- Name: RecipeIngredient PK_RecipeIngredient; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeIngredient"
    ADD CONSTRAINT "PK_RecipeIngredient" PRIMARY KEY ("RecipeId", "IngredientId", "SortOrder");


--
-- Name: RecipeNote PK_RecipeNote; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeNote"
    ADD CONSTRAINT "PK_RecipeNote" PRIMARY KEY ("Id");


--
-- Name: RecipeNutrition PK_RecipeNutrition; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeNutrition"
    ADD CONSTRAINT "PK_RecipeNutrition" PRIMARY KEY ("Id");


--
-- Name: RecipeNutritionCheck PK_RecipeNutritionCheck; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeNutritionCheck"
    ADD CONSTRAINT "PK_RecipeNutritionCheck" PRIMARY KEY ("RecipeId");


--
-- Name: RecipePurgeWording PK_RecipePurgeWording; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipePurgeWording"
    ADD CONSTRAINT "PK_RecipePurgeWording" PRIMARY KEY ("Id");


--
-- Name: RecipeRating PK_RecipeRating; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeRating"
    ADD CONSTRAINT "PK_RecipeRating" PRIMARY KEY ("Id");


--
-- Name: RecipeRemoval PK_RecipeRemoval; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeRemoval"
    ADD CONSTRAINT "PK_RecipeRemoval" PRIMARY KEY ("Id");


--
-- Name: RecipeRemovalRun PK_RecipeRemovalRun; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeRemovalRun"
    ADD CONSTRAINT "PK_RecipeRemovalRun" PRIMARY KEY ("Id");


--
-- Name: RecipeReprocessJournal PK_RecipeReprocessJournal; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeReprocessJournal"
    ADD CONSTRAINT "PK_RecipeReprocessJournal" PRIMARY KEY ("Id");


--
-- Name: RecipeSettings PK_RecipeSettings; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeSettings"
    ADD CONSTRAINT "PK_RecipeSettings" PRIMARY KEY ("Id");


--
-- Name: RecipeShareToken PK_RecipeShareToken; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeShareToken"
    ADD CONSTRAINT "PK_RecipeShareToken" PRIMARY KEY ("Id");


--
-- Name: RecipeSoundness PK_RecipeSoundness; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeSoundness"
    ADD CONSTRAINT "PK_RecipeSoundness" PRIMARY KEY ("Id");


--
-- Name: RecipeSourceEra PK_RecipeSourceEra; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeSourceEra"
    ADD CONSTRAINT "PK_RecipeSourceEra" PRIMARY KEY ("Id");


--
-- Name: RecipeStep PK_RecipeStep; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeStep"
    ADD CONSTRAINT "PK_RecipeStep" PRIMARY KEY ("RecipeId", "StepNumber");


--
-- Name: RecipeSubstitution PK_RecipeSubstitution; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeSubstitution"
    ADD CONSTRAINT "PK_RecipeSubstitution" PRIMARY KEY ("Id");


--
-- Name: RecipeSubstitutionStepEffect PK_RecipeSubstitutionStepEffect; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeSubstitutionStepEffect"
    ADD CONSTRAINT "PK_RecipeSubstitutionStepEffect" PRIMARY KEY ("Id");


--
-- Name: RecipeTag PK_RecipeTag; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeTag"
    ADD CONSTRAINT "PK_RecipeTag" PRIMARY KEY ("Id");


--
-- Name: RecipeTimelineEvent PK_RecipeTimelineEvent; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeTimelineEvent"
    ADD CONSTRAINT "PK_RecipeTimelineEvent" PRIMARY KEY ("Id");


--
-- Name: RecipeTool PK_RecipeTool; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeTool"
    ADD CONSTRAINT "PK_RecipeTool" PRIMARY KEY ("Id");


--
-- Name: RecipeVariation PK_RecipeVariation; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeVariation"
    ADD CONSTRAINT "PK_RecipeVariation" PRIMARY KEY ("Id");


--
-- Name: RecipeVariationItem PK_RecipeVariationItem; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeVariationItem"
    ADD CONSTRAINT "PK_RecipeVariationItem" PRIMARY KEY ("Id");


--
-- Name: ReprocessCandidate PK_ReprocessCandidate; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."ReprocessCandidate"
    ADD CONSTRAINT "PK_ReprocessCandidate" PRIMARY KEY ("Id");


--
-- Name: ScrapedDocument PK_ScrapedDocument; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."ScrapedDocument"
    ADD CONSTRAINT "PK_ScrapedDocument" PRIMARY KEY ("Id");


--
-- Name: ScrapingReport PK_ScrapingReport; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."ScrapingReport"
    ADD CONSTRAINT "PK_ScrapingReport" PRIMARY KEY ("Id");


--
-- Name: ScrapingSource PK_ScrapingSource; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."ScrapingSource"
    ADD CONSTRAINT "PK_ScrapingSource" PRIMARY KEY ("Id");


--
-- Name: SourceCandidate PK_SourceCandidate; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."SourceCandidate"
    ADD CONSTRAINT "PK_SourceCandidate" PRIMARY KEY ("Id");


--
-- Name: SourceCheck PK_SourceCheck; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."SourceCheck"
    ADD CONSTRAINT "PK_SourceCheck" PRIMARY KEY ("Id");


--
-- Name: SourceDiscoveryRun PK_SourceDiscoveryRun; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."SourceDiscoveryRun"
    ADD CONSTRAINT "PK_SourceDiscoveryRun" PRIMARY KEY ("Id");


--
-- Name: SourceRefusingHost PK_SourceRefusingHost; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."SourceRefusingHost"
    ADD CONSTRAINT "PK_SourceRefusingHost" PRIMARY KEY ("Id");


--
-- Name: SourceRightsRecord PK_SourceRightsRecord; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."SourceRightsRecord"
    ADD CONSTRAINT "PK_SourceRightsRecord" PRIMARY KEY ("Id");


--
-- Name: Tag PK_Tag; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."Tag"
    ADD CONSTRAINT "PK_Tag" PRIMARY KEY ("Id");


--
-- Name: WordingLexicon PK_WordingLexicon; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."WordingLexicon"
    ADD CONSTRAINT "PK_WordingLexicon" PRIMARY KEY ("Id");


--
-- Name: recipe_type_index PK_recipe_type_index; Type: CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe.recipe_type_index
    ADD CONSTRAINT "PK_recipe_type_index" PRIMARY KEY ("RecipeId", "RecipeTypeId");


--
-- Name: Group PK_Group; Type: CONSTRAINT; Schema: reference; Owner: -
--

ALTER TABLE ONLY reference."Group"
    ADD CONSTRAINT "PK_Group" PRIMARY KEY ("Id");


--
-- Name: Reference PK_Reference; Type: CONSTRAINT; Schema: reference; Owner: -
--

ALTER TABLE ONLY reference."Reference"
    ADD CONSTRAINT "PK_Reference" PRIMARY KEY ("Id");


--
-- Name: ReferenceIndex PK_ReferenceIndex; Type: CONSTRAINT; Schema: reference; Owner: -
--

ALTER TABLE ONLY reference."ReferenceIndex"
    ADD CONSTRAINT "PK_ReferenceIndex" PRIMARY KEY ("ReferenceId", "GroupId");


--
-- Name: RetailPackaging PK_RetailPackaging; Type: CONSTRAINT; Schema: reference; Owner: -
--

ALTER TABLE ONLY reference."RetailPackaging"
    ADD CONSTRAINT "PK_RetailPackaging" PRIMARY KEY ("Id");


--
-- Name: GroceryConnection PK_GroceryConnection; Type: CONSTRAINT; Schema: shopping; Owner: -
--

ALTER TABLE ONLY shopping."GroceryConnection"
    ADD CONSTRAINT "PK_GroceryConnection" PRIMARY KEY ("Id");


--
-- Name: HouseholdShoppingCheck PK_HouseholdShoppingCheck; Type: CONSTRAINT; Schema: shopping; Owner: -
--

ALTER TABLE ONLY shopping."HouseholdShoppingCheck"
    ADD CONSTRAINT "PK_HouseholdShoppingCheck" PRIMARY KEY ("Id");


--
-- Name: HouseholdShoppingItem PK_HouseholdShoppingItem; Type: CONSTRAINT; Schema: shopping; Owner: -
--

ALTER TABLE ONLY shopping."HouseholdShoppingItem"
    ADD CONSTRAINT "PK_HouseholdShoppingItem" PRIMARY KEY ("Id");


--
-- Name: PantryItem PK_PantryItem; Type: CONSTRAINT; Schema: shopping; Owner: -
--

ALTER TABLE ONLY shopping."PantryItem"
    ADD CONSTRAINT "PK_PantryItem" PRIMARY KEY ("Id");


--
-- Name: ShoppingList PK_ShoppingList; Type: CONSTRAINT; Schema: shopping; Owner: -
--

ALTER TABLE ONLY shopping."ShoppingList"
    ADD CONSTRAINT "PK_ShoppingList" PRIMARY KEY ("Id");


--
-- Name: ShoppingListCategory PK_ShoppingListCategory; Type: CONSTRAINT; Schema: shopping; Owner: -
--

ALTER TABLE ONLY shopping."ShoppingListCategory"
    ADD CONSTRAINT "PK_ShoppingListCategory" PRIMARY KEY ("Id");


--
-- Name: ShoppingListGenerationHistory PK_ShoppingListGenerationHistory; Type: CONSTRAINT; Schema: shopping; Owner: -
--

ALTER TABLE ONLY shopping."ShoppingListGenerationHistory"
    ADD CONSTRAINT "PK_ShoppingListGenerationHistory" PRIMARY KEY ("Id");


--
-- Name: ShoppingListGroup PK_ShoppingListGroup; Type: CONSTRAINT; Schema: shopping; Owner: -
--

ALTER TABLE ONLY shopping."ShoppingListGroup"
    ADD CONSTRAINT "PK_ShoppingListGroup" PRIMARY KEY ("Id");


--
-- Name: ShoppingListItem PK_ShoppingListItem; Type: CONSTRAINT; Schema: shopping; Owner: -
--

ALTER TABLE ONLY shopping."ShoppingListItem"
    ADD CONSTRAINT "PK_ShoppingListItem" PRIMARY KEY ("Id");


--
-- Name: ShoppingListLabel PK_ShoppingListLabel; Type: CONSTRAINT; Schema: shopping; Owner: -
--

ALTER TABLE ONLY shopping."ShoppingListLabel"
    ADD CONSTRAINT "PK_ShoppingListLabel" PRIMARY KEY ("Id");


--
-- Name: ShoppingListShares PK_ShoppingListShares; Type: CONSTRAINT; Schema: shopping; Owner: -
--

ALTER TABLE ONLY shopping."ShoppingListShares"
    ADD CONSTRAINT "PK_ShoppingListShares" PRIMARY KEY ("Id");


--
-- Name: ShoppingPreference PK_ShoppingPreference; Type: CONSTRAINT; Schema: shopping; Owner: -
--

ALTER TABLE ONLY shopping."ShoppingPreference"
    ADD CONSTRAINT "PK_ShoppingPreference" PRIMARY KEY ("Id");


--
-- Name: ShoppingTrip PK_ShoppingTrip; Type: CONSTRAINT; Schema: shopping; Owner: -
--

ALTER TABLE ONLY shopping."ShoppingTrip"
    ADD CONSTRAINT "PK_ShoppingTrip" PRIMARY KEY ("Id");


--
-- Name: shopping_trip_meal_index PK_shopping_trip_meal_index; Type: CONSTRAINT; Schema: shopping; Owner: -
--

ALTER TABLE ONLY shopping.shopping_trip_meal_index
    ADD CONSTRAINT "PK_shopping_trip_meal_index" PRIMARY KEY ("ShoppingTripId", "MealId");


--
-- Name: IX_AuditLogEntry_ChangedByPersonId; Type: INDEX; Schema: audit; Owner: -
--

CREATE INDEX "IX_AuditLogEntry_ChangedByPersonId" ON audit."AuditLogEntry" USING btree ("ChangedByPersonId");


--
-- Name: IX_AuditLogEntry_EntityType_ChangeType_EntityId; Type: INDEX; Schema: audit; Owner: -
--

CREATE INDEX "IX_AuditLogEntry_EntityType_ChangeType_EntityId" ON audit."AuditLogEntry" USING btree ("EntityType", "ChangeType", "EntityId");


--
-- Name: EmailIndex; Type: INDEX; Schema: auth; Owner: -
--

CREATE INDEX "EmailIndex" ON auth."AspNetUsers" USING btree ("NormalizedEmail");


--
-- Name: IX_AspNetRoleClaims_RoleId; Type: INDEX; Schema: auth; Owner: -
--

CREATE INDEX "IX_AspNetRoleClaims_RoleId" ON auth."AspNetRoleClaims" USING btree ("RoleId");


--
-- Name: IX_AspNetUserClaims_UserId; Type: INDEX; Schema: auth; Owner: -
--

CREATE INDEX "IX_AspNetUserClaims_UserId" ON auth."AspNetUserClaims" USING btree ("UserId");


--
-- Name: IX_AspNetUserLogins_UserId; Type: INDEX; Schema: auth; Owner: -
--

CREATE INDEX "IX_AspNetUserLogins_UserId" ON auth."AspNetUserLogins" USING btree ("UserId");


--
-- Name: IX_AspNetUserRoles_RoleId; Type: INDEX; Schema: auth; Owner: -
--

CREATE INDEX "IX_AspNetUserRoles_RoleId" ON auth."AspNetUserRoles" USING btree ("RoleId");


--
-- Name: IX_HouseholdEntityPersonEntity_MembersId; Type: INDEX; Schema: auth; Owner: -
--

CREATE INDEX "IX_HouseholdEntityPersonEntity_MembersId" ON auth."HouseholdEntityPersonEntity" USING btree ("MembersId");


--
-- Name: IX_HouseholdEntityRecipeEntity_MadeRecipesId; Type: INDEX; Schema: auth; Owner: -
--

CREATE INDEX "IX_HouseholdEntityRecipeEntity_MadeRecipesId" ON auth."HouseholdEntityRecipeEntity" USING btree ("MadeRecipesId");


--
-- Name: IX_OpenIddictApplications_ClientId; Type: INDEX; Schema: auth; Owner: -
--

CREATE UNIQUE INDEX "IX_OpenIddictApplications_ClientId" ON auth."OpenIddictApplications" USING btree ("ClientId");


--
-- Name: IX_OpenIddictAuthorizations_ApplicationId_Status_Subject_Type; Type: INDEX; Schema: auth; Owner: -
--

CREATE INDEX "IX_OpenIddictAuthorizations_ApplicationId_Status_Subject_Type" ON auth."OpenIddictAuthorizations" USING btree ("ApplicationId", "Status", "Subject", "Type");


--
-- Name: IX_OpenIddictScopes_Name; Type: INDEX; Schema: auth; Owner: -
--

CREATE UNIQUE INDEX "IX_OpenIddictScopes_Name" ON auth."OpenIddictScopes" USING btree ("Name");


--
-- Name: IX_OpenIddictTokens_ApplicationId_Status_Subject_Type; Type: INDEX; Schema: auth; Owner: -
--

CREATE INDEX "IX_OpenIddictTokens_ApplicationId_Status_Subject_Type" ON auth."OpenIddictTokens" USING btree ("ApplicationId", "Status", "Subject", "Type");


--
-- Name: IX_OpenIddictTokens_AuthorizationId; Type: INDEX; Schema: auth; Owner: -
--

CREATE INDEX "IX_OpenIddictTokens_AuthorizationId" ON auth."OpenIddictTokens" USING btree ("AuthorizationId");


--
-- Name: IX_OpenIddictTokens_ReferenceId; Type: INDEX; Schema: auth; Owner: -
--

CREATE UNIQUE INDEX "IX_OpenIddictTokens_ReferenceId" ON auth."OpenIddictTokens" USING btree ("ReferenceId");


--
-- Name: IX_PlatformFeature_Key; Type: INDEX; Schema: auth; Owner: -
--

CREATE UNIQUE INDEX "IX_PlatformFeature_Key" ON auth."PlatformFeature" USING btree ("Key");


--
-- Name: RoleNameIndex; Type: INDEX; Schema: auth; Owner: -
--

CREATE UNIQUE INDEX "RoleNameIndex" ON auth."AspNetRoles" USING btree ("NormalizedName");


--
-- Name: UserNameIndex; Type: INDEX; Schema: auth; Owner: -
--

CREATE UNIQUE INDEX "UserNameIndex" ON auth."AspNetUsers" USING btree ("NormalizedUserName");


--
-- Name: IX_MessageThreadParticipant_PersonId; Type: INDEX; Schema: communication; Owner: -
--

CREATE INDEX "IX_MessageThreadParticipant_PersonId" ON communication."MessageThreadParticipant" USING btree ("PersonId");


--
-- Name: IX_MessageThread_IngredientId; Type: INDEX; Schema: communication; Owner: -
--

CREATE INDEX "IX_MessageThread_IngredientId" ON communication."MessageThread" USING btree ("IngredientId");


--
-- Name: IX_MessageThread_PlanId; Type: INDEX; Schema: communication; Owner: -
--

CREATE INDEX "IX_MessageThread_PlanId" ON communication."MessageThread" USING btree ("PlanId");


--
-- Name: IX_MessageThread_RecipeId; Type: INDEX; Schema: communication; Owner: -
--

CREATE INDEX "IX_MessageThread_RecipeId" ON communication."MessageThread" USING btree ("RecipeId");


--
-- Name: IX_Message_MessageThreadId; Type: INDEX; Schema: communication; Owner: -
--

CREATE INDEX "IX_Message_MessageThreadId" ON communication."Message" USING btree ("MessageThreadId");


--
-- Name: IX_Message_SenderPersonId; Type: INDEX; Schema: communication; Owner: -
--

CREATE INDEX "IX_Message_SenderPersonId" ON communication."Message" USING btree ("SenderPersonId");


--
-- Name: IX_CurationFeedback_AdminId; Type: INDEX; Schema: curation; Owner: -
--

CREATE INDEX "IX_CurationFeedback_AdminId" ON curation."CurationFeedback" USING btree ("AdminId");


--
-- Name: IX_CurationFeedback_EntityTypeId; Type: INDEX; Schema: curation; Owner: -
--

CREATE INDEX "IX_CurationFeedback_EntityTypeId" ON curation."CurationFeedback" USING btree ("EntityTypeId");


--
-- Name: IX_CurationFeedback_FeedbackTypeId; Type: INDEX; Schema: curation; Owner: -
--

CREATE INDEX "IX_CurationFeedback_FeedbackTypeId" ON curation."CurationFeedback" USING btree ("FeedbackTypeId");


--
-- Name: IX_FoodCatalogProposal_IngredientId; Type: INDEX; Schema: curation; Owner: -
--

CREATE INDEX "IX_FoodCatalogProposal_IngredientId" ON curation."FoodCatalogProposal" USING btree ("IngredientId") WHERE ("IngredientId" IS NOT NULL);


--
-- Name: IX_FoodCatalogProposal_Status_Batch; Type: INDEX; Schema: curation; Owner: -
--

CREATE INDEX "IX_FoodCatalogProposal_Status_Batch" ON curation."FoodCatalogProposal" USING btree ("Status", "Batch");


--
-- Name: IX_LaneDecision_Lane_Tier_AuditedAt; Type: INDEX; Schema: curation; Owner: -
--

CREATE INDEX "IX_LaneDecision_Lane_Tier_AuditedAt" ON curation."LaneDecision" USING btree ("Lane", "Tier", "AuditedAt") WHERE ("AuditOutcome" IS NOT NULL);


--
-- Name: IX_LaneDecision_Lane_Tier_CreatedDate; Type: INDEX; Schema: curation; Owner: -
--

CREATE INDEX "IX_LaneDecision_Lane_Tier_CreatedDate" ON curation."LaneDecision" USING btree ("Lane", "Tier", "CreatedDate");


--
-- Name: IX_LaneState_Lane_Tier; Type: INDEX; Schema: curation; Owner: -
--

CREATE UNIQUE INDEX "IX_LaneState_Lane_Tier" ON curation."LaneState" USING btree ("Lane", "Tier");


--
-- Name: IX_MeasurementCategory_BaseUnitId; Type: INDEX; Schema: measurement; Owner: -
--

CREATE INDEX "IX_MeasurementCategory_BaseUnitId" ON measurement."MeasurementCategory" USING btree ("BaseUnitId");


--
-- Name: IX_MeasurementConversion_FromMeasurementId; Type: INDEX; Schema: measurement; Owner: -
--

CREATE INDEX "IX_MeasurementConversion_FromMeasurementId" ON measurement."MeasurementConversion" USING btree ("FromMeasurementId");


--
-- Name: IX_MeasurementConversion_ToMeasurementId; Type: INDEX; Schema: measurement; Owner: -
--

CREATE INDEX "IX_MeasurementConversion_ToMeasurementId" ON measurement."MeasurementConversion" USING btree ("ToMeasurementId");


--
-- Name: IX_Measurement_DefaultMeasurementId; Type: INDEX; Schema: measurement; Owner: -
--

CREATE INDEX "IX_Measurement_DefaultMeasurementId" ON measurement."Measurement" USING btree ("DefaultMeasurementId");


--
-- Name: IX_Measurement_IngredientId; Type: INDEX; Schema: measurement; Owner: -
--

CREATE INDEX "IX_Measurement_IngredientId" ON measurement."Measurement" USING btree ("IngredientId");


--
-- Name: IX_Measurement_MeasurementCategoryId; Type: INDEX; Schema: measurement; Owner: -
--

CREATE INDEX "IX_Measurement_MeasurementCategoryId" ON measurement."Measurement" USING btree ("MeasurementCategoryId");


--
-- Name: IX_Measurement_NutrientId; Type: INDEX; Schema: measurement; Owner: -
--

CREATE INDEX "IX_Measurement_NutrientId" ON measurement."Measurement" USING btree ("NutrientId");


--
-- Name: IX_Measurement_NutrientMeasurementEntity_DefaultMeasurementId; Type: INDEX; Schema: measurement; Owner: -
--

CREATE INDEX "IX_Measurement_NutrientMeasurementEntity_DefaultMeasurementId" ON measurement."Measurement" USING btree ("NutrientMeasurementEntity_DefaultMeasurementId");


--
-- Name: IX_Measurement_PreferredMeasurementId; Type: INDEX; Schema: measurement; Owner: -
--

CREATE INDEX "IX_Measurement_PreferredMeasurementId" ON measurement."Measurement" USING btree ("PreferredMeasurementId");


--
-- Name: IX_Measurement_StandardMeasurementId; Type: INDEX; Schema: measurement; Owner: -
--

CREATE INDEX "IX_Measurement_StandardMeasurementId" ON measurement."Measurement" USING btree ("StandardMeasurementId");


--
-- Name: IX_IngredientContainerSize_IngredientId_ContainerKind_Era_Size~; Type: INDEX; Schema: nutrient; Owner: -
--

CREATE INDEX "IX_IngredientContainerSize_IngredientId_ContainerKind_Era_Size~" ON nutrient."IngredientContainerSize" USING btree ("IngredientId", "ContainerKind", "Era", "SizeWord");


--
-- Name: IX_IngredientContainerSize_Status; Type: INDEX; Schema: nutrient; Owner: -
--

CREATE INDEX "IX_IngredientContainerSize_Status" ON nutrient."IngredientContainerSize" USING btree ("Status");


--
-- Name: IX_IngredientNutrient_IngredientId_NutrientId; Type: INDEX; Schema: nutrient; Owner: -
--

CREATE UNIQUE INDEX "IX_IngredientNutrient_IngredientId_NutrientId" ON nutrient."IngredientNutrient" USING btree ("IngredientId", "NutrientId");


--
-- Name: IX_IngredientNutrient_MeasurementId; Type: INDEX; Schema: nutrient; Owner: -
--

CREATE INDEX "IX_IngredientNutrient_MeasurementId" ON nutrient."IngredientNutrient" USING btree ("MeasurementId");


--
-- Name: IX_IngredientNutrient_NutrientId; Type: INDEX; Schema: nutrient; Owner: -
--

CREATE INDEX "IX_IngredientNutrient_NutrientId" ON nutrient."IngredientNutrient" USING btree ("NutrientId");


--
-- Name: IX_NutrientGuideline_GoalTypeId; Type: INDEX; Schema: nutrient; Owner: -
--

CREATE INDEX "IX_NutrientGuideline_GoalTypeId" ON nutrient."NutrientGuideline" USING btree ("GoalTypeId");


--
-- Name: IX_NutrientGuideline_MeasurementId; Type: INDEX; Schema: nutrient; Owner: -
--

CREATE INDEX "IX_NutrientGuideline_MeasurementId" ON nutrient."NutrientGuideline" USING btree ("MeasurementId");


--
-- Name: IX_NutrientGuideline_NutrientId; Type: INDEX; Schema: nutrient; Owner: -
--

CREATE INDEX "IX_NutrientGuideline_NutrientId" ON nutrient."NutrientGuideline" USING btree ("NutrientId");


--
-- Name: IX_Nutrient_DefaultMeasurementId; Type: INDEX; Schema: nutrient; Owner: -
--

CREATE INDEX "IX_Nutrient_DefaultMeasurementId" ON nutrient."Nutrient" USING btree ("DefaultMeasurementId");


--
-- Name: IX_Nutrient_FdcId; Type: INDEX; Schema: nutrient; Owner: -
--

CREATE UNIQUE INDEX "IX_Nutrient_FdcId" ON nutrient."Nutrient" USING btree ("FdcId") WHERE ("FdcId" IS NOT NULL);


--
-- Name: IX_Nutrient_Name_DefaultMeasurementId; Type: INDEX; Schema: nutrient; Owner: -
--

CREATE UNIQUE INDEX "IX_Nutrient_Name_DefaultMeasurementId" ON nutrient."Nutrient" USING btree ("Name", "DefaultMeasurementId") WHERE ("FdcId" IS NOT NULL);


--
-- Name: IX_Nutrient_ParentNutrientId; Type: INDEX; Schema: nutrient; Owner: -
--

CREATE INDEX "IX_Nutrient_ParentNutrientId" ON nutrient."Nutrient" USING btree ("ParentNutrientId");


--
-- Name: IX_ApiToken_TokenHash; Type: INDEX; Schema: person; Owner: -
--

CREATE UNIQUE INDEX "IX_ApiToken_TokenHash" ON person."ApiToken" USING btree ("TokenHash");


--
-- Name: IX_ApiToken_UserId; Type: INDEX; Schema: person; Owner: -
--

CREATE INDEX "IX_ApiToken_UserId" ON person."ApiToken" USING btree ("UserId");


--
-- Name: IX_Invitation_Code; Type: INDEX; Schema: person; Owner: -
--

CREATE UNIQUE INDEX "IX_Invitation_Code" ON person."Invitation" USING btree ("Code");


--
-- Name: IX_Invitation_InviteePersonId; Type: INDEX; Schema: person; Owner: -
--

CREATE INDEX "IX_Invitation_InviteePersonId" ON person."Invitation" USING btree ("InviteePersonId");


--
-- Name: IX_Invitation_InviterPersonId; Type: INDEX; Schema: person; Owner: -
--

CREATE INDEX "IX_Invitation_InviterPersonId" ON person."Invitation" USING btree ("InviterPersonId");


--
-- Name: IX_Invitation_PlanId; Type: INDEX; Schema: person; Owner: -
--

CREATE INDEX "IX_Invitation_PlanId" ON person."Invitation" USING btree ("PlanId");


--
-- Name: IX_PersonAttribute_AttributeTypeId; Type: INDEX; Schema: person; Owner: -
--

CREATE INDEX "IX_PersonAttribute_AttributeTypeId" ON person."PersonAttribute" USING btree ("AttributeTypeId");


--
-- Name: IX_PersonAttribute_PersonId; Type: INDEX; Schema: person; Owner: -
--

CREATE INDEX "IX_PersonAttribute_PersonId" ON person."PersonAttribute" USING btree ("PersonId");


--
-- Name: IX_Person_UserId; Type: INDEX; Schema: person; Owner: -
--

CREATE UNIQUE INDEX "IX_Person_UserId" ON person."Person" USING btree ("UserId") WHERE ("UserId" IS NOT NULL);


--
-- Name: IX_DietFoodFact_IngredientId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_DietFoodFact_IngredientId" ON plan."DietFoodFact" USING btree ("IngredientId");


--
-- Name: IX_DietGateBuild_State_Id; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_DietGateBuild_State_Id" ON plan."DietGateBuild" USING btree ("State", "Id");


--
-- Name: IX_DietGateSet_BuildId_CriteriaKey; Type: INDEX; Schema: plan; Owner: -
--

CREATE UNIQUE INDEX "IX_DietGateSet_BuildId_CriteriaKey" ON plan."DietGateSet" USING btree ("BuildId", "CriteriaKey");


--
-- Name: IX_DietGateWrite_RecipeId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_DietGateWrite_RecipeId" ON plan."DietGateWrite" USING btree ("RecipeId");


--
-- Name: IX_DietRecipeFlag_RecipeId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_DietRecipeFlag_RecipeId" ON plan."DietRecipeFlag" USING btree ("RecipeId");


--
-- Name: IX_EnrollmentEvent_HouseholdId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_EnrollmentEvent_HouseholdId" ON plan."EnrollmentEvent" USING btree ("HouseholdId");


--
-- Name: IX_EnrollmentEvent_InviteTokenId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_EnrollmentEvent_InviteTokenId" ON plan."EnrollmentEvent" USING btree ("InviteTokenId");


--
-- Name: IX_EnrollmentEvent_PersonId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_EnrollmentEvent_PersonId" ON plan."EnrollmentEvent" USING btree ("PersonId");


--
-- Name: IX_EnrollmentEvent_ProcessedAt; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_EnrollmentEvent_ProcessedAt" ON plan."EnrollmentEvent" USING btree ("ProcessedAt");


--
-- Name: IX_FoodGroupRule_FoodGroupId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_FoodGroupRule_FoodGroupId" ON plan."FoodGroupRule" USING btree ("FoodGroupId");


--
-- Name: IX_FoodGroupRule_HouseholdId_FoodGroupId_Timeframe_MealTypeId; Type: INDEX; Schema: plan; Owner: -
--

CREATE UNIQUE INDEX "IX_FoodGroupRule_HouseholdId_FoodGroupId_Timeframe_MealTypeId" ON plan."FoodGroupRule" USING btree ("HouseholdId", "FoodGroupId", "Timeframe", "MealTypeId");


--
-- Name: IX_FoodGroupRule_MealTypeId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_FoodGroupRule_MealTypeId" ON plan."FoodGroupRule" USING btree ("MealTypeId");


--
-- Name: IX_GoalItem_GoalId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_GoalItem_GoalId" ON plan."GoalItem" USING btree ("GoalId");


--
-- Name: IX_GoalItem_IngredientId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_GoalItem_IngredientId" ON plan."GoalItem" USING btree ("IngredientId");


--
-- Name: IX_GoalItem_MeasurementId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_GoalItem_MeasurementId" ON plan."GoalItem" USING btree ("MeasurementId");


--
-- Name: IX_GoalItem_NutrientId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_GoalItem_NutrientId" ON plan."GoalItem" USING btree ("NutrientId");


--
-- Name: IX_GoalItem_TimeframeTypeId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_GoalItem_TimeframeTypeId" ON plan."GoalItem" USING btree ("TimeframeTypeId");


--
-- Name: IX_Goal_GoalTypeId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_Goal_GoalTypeId" ON plan."Goal" USING btree ("GoalTypeId");


--
-- Name: IX_Goal_PlanId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_Goal_PlanId" ON plan."Goal" USING btree ("PlanId");


--
-- Name: IX_HouseholdCookbookRecipe_HouseholdCookbookId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_HouseholdCookbookRecipe_HouseholdCookbookId" ON plan."HouseholdCookbookRecipe" USING btree ("HouseholdCookbookId");


--
-- Name: IX_HouseholdCookbookRecipe_RecipeId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_HouseholdCookbookRecipe_RecipeId" ON plan."HouseholdCookbookRecipe" USING btree ("RecipeId");


--
-- Name: IX_HouseholdCookbook_HouseholdId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_HouseholdCookbook_HouseholdId" ON plan."HouseholdCookbook" USING btree ("HouseholdId");


--
-- Name: IX_HouseholdEntityPlanEntity_PlansId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_HouseholdEntityPlanEntity_PlansId" ON plan."HouseholdEntityPlanEntity" USING btree ("PlansId");


--
-- Name: IX_HouseholdEventNotifier_HouseholdId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_HouseholdEventNotifier_HouseholdId" ON plan."HouseholdEventNotifier" USING btree ("HouseholdId");


--
-- Name: IX_HouseholdIngredient_HouseholdId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_HouseholdIngredient_HouseholdId" ON plan."HouseholdIngredient" USING btree ("HouseholdId");


--
-- Name: IX_HouseholdIngredient_IngredientId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_HouseholdIngredient_IngredientId" ON plan."HouseholdIngredient" USING btree ("IngredientId");


--
-- Name: IX_HouseholdInviteToken_HouseholdId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_HouseholdInviteToken_HouseholdId" ON plan."HouseholdInviteToken" USING btree ("HouseholdId");


--
-- Name: IX_HouseholdMember_HouseholdId_PersonId; Type: INDEX; Schema: plan; Owner: -
--

CREATE UNIQUE INDEX "IX_HouseholdMember_HouseholdId_PersonId" ON plan."HouseholdMember" USING btree ("HouseholdId", "PersonId");


--
-- Name: IX_HouseholdMember_PersonId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_HouseholdMember_PersonId" ON plan."HouseholdMember" USING btree ("PersonId");


--
-- Name: IX_HouseholdPreference_HouseholdId_PreferenceKey; Type: INDEX; Schema: plan; Owner: -
--

CREATE UNIQUE INDEX "IX_HouseholdPreference_HouseholdId_PreferenceKey" ON plan."HouseholdPreference" USING btree ("HouseholdId", "PreferenceKey");


--
-- Name: IX_HouseholdRecipeAction_ActorId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_HouseholdRecipeAction_ActorId" ON plan."HouseholdRecipeAction" USING btree ("ActorId");


--
-- Name: IX_HouseholdRecipeAction_HouseholdId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_HouseholdRecipeAction_HouseholdId" ON plan."HouseholdRecipeAction" USING btree ("HouseholdId");


--
-- Name: IX_HouseholdRecipeAction_RecipeId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_HouseholdRecipeAction_RecipeId" ON plan."HouseholdRecipeAction" USING btree ("RecipeId");


--
-- Name: IX_HouseholdRecipe_HouseholdId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_HouseholdRecipe_HouseholdId" ON plan."HouseholdRecipe" USING btree ("HouseholdId");


--
-- Name: IX_HouseholdRecipe_RecipeId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_HouseholdRecipe_RecipeId" ON plan."HouseholdRecipe" USING btree ("RecipeId");


--
-- Name: IX_HouseholdTool_HouseholdId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_HouseholdTool_HouseholdId" ON plan."HouseholdTool" USING btree ("HouseholdId");


--
-- Name: IX_HouseholdTool_ToolId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_HouseholdTool_ToolId" ON plan."HouseholdTool" USING btree ("ToolId");


--
-- Name: IX_HouseholdWebhook_HouseholdId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_HouseholdWebhook_HouseholdId" ON plan."HouseholdWebhook" USING btree ("HouseholdId");


--
-- Name: IX_Household_HouseholdGroupId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_Household_HouseholdGroupId" ON plan."Household" USING btree ("HouseholdGroupId");


--
-- Name: IX_Household_ManagedBy; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_Household_ManagedBy" ON plan."Household" USING btree ("ManagedBy");


--
-- Name: IX_MacroGoal_HouseholdId; Type: INDEX; Schema: plan; Owner: -
--

CREATE UNIQUE INDEX "IX_MacroGoal_HouseholdId" ON plan."MacroGoal" USING btree ("HouseholdId") WHERE ("HouseholdId" IS NOT NULL);


--
-- Name: IX_MacroGoal_PersonId; Type: INDEX; Schema: plan; Owner: -
--

CREATE UNIQUE INDEX "IX_MacroGoal_PersonId" ON plan."MacroGoal" USING btree ("PersonId") WHERE ("PersonId" IS NOT NULL);


--
-- Name: IX_MealPlanExclusion_HouseholdId_PersonId_Date_MealTypeId; Type: INDEX; Schema: plan; Owner: -
--

CREATE UNIQUE INDEX "IX_MealPlanExclusion_HouseholdId_PersonId_Date_MealTypeId" ON plan."MealPlanExclusion" USING btree ("HouseholdId", "PersonId", "Date", "MealTypeId");


--
-- Name: IX_MealPlanExclusion_MealTypeId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_MealPlanExclusion_MealTypeId" ON plan."MealPlanExclusion" USING btree ("MealTypeId");


--
-- Name: IX_MealPlanExclusion_PersonId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_MealPlanExclusion_PersonId" ON plan."MealPlanExclusion" USING btree ("PersonId");


--
-- Name: IX_MealPlanRule_DayOfWeekId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_MealPlanRule_DayOfWeekId" ON plan."MealPlanRule" USING btree ("DayOfWeekId");


--
-- Name: IX_MealPlanRule_HouseholdId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_MealPlanRule_HouseholdId" ON plan."MealPlanRule" USING btree ("HouseholdId");


--
-- Name: IX_MealPlanRule_MealTypeId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_MealPlanRule_MealTypeId" ON plan."MealPlanRule" USING btree ("MealTypeId");


--
-- Name: IX_MealPlan_AuthorId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_MealPlan_AuthorId" ON plan."MealPlan" USING btree ("AuthorId");


--
-- Name: IX_MealPlan_HouseholdId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_MealPlan_HouseholdId" ON plan."MealPlan" USING btree ("HouseholdId");


--
-- Name: IX_MealPlan_IngredientId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_MealPlan_IngredientId" ON plan."MealPlan" USING btree ("IngredientId");


--
-- Name: IX_MealPlan_MealTypeId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_MealPlan_MealTypeId" ON plan."MealPlan" USING btree ("MealTypeId");


--
-- Name: IX_MealPlan_MeasurementId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_MealPlan_MeasurementId" ON plan."MealPlan" USING btree ("MeasurementId");


--
-- Name: IX_MealPlan_RecipeId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_MealPlan_RecipeId" ON plan."MealPlan" USING btree ("RecipeId");


--
-- Name: IX_Meal_MealTypeId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_Meal_MealTypeId" ON plan."Meal" USING btree ("MealTypeId");


--
-- Name: IX_Meal_PlanId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_Meal_PlanId" ON plan."Meal" USING btree ("PlanId");


--
-- Name: IX_MemberPolicy_HouseholdId_PersonId; Type: INDEX; Schema: plan; Owner: -
--

CREATE UNIQUE INDEX "IX_MemberPolicy_HouseholdId_PersonId" ON plan."MemberPolicy" USING btree ("HouseholdId", "PersonId");


--
-- Name: IX_MemberPolicy_PersonId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_MemberPolicy_PersonId" ON plan."MemberPolicy" USING btree ("PersonId");


--
-- Name: IX_PlanParticipant_PersonId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_PlanParticipant_PersonId" ON plan."PlanParticipant" USING btree ("PersonId");


--
-- Name: IX_PlanParticipant_RoleRefId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_PlanParticipant_RoleRefId" ON plan."PlanParticipant" USING btree ("RoleRefId");


--
-- Name: IX_Plan_AuthorId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_Plan_AuthorId" ON plan."Plan" USING btree ("AuthorId");


--
-- Name: IX_Plan_CurationStatusId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_Plan_CurationStatusId" ON plan."Plan" USING btree ("CurationStatusId");


--
-- Name: IX_Plan_InvitationCode; Type: INDEX; Schema: plan; Owner: -
--

CREATE UNIQUE INDEX "IX_Plan_InvitationCode" ON plan."Plan" USING btree ("InvitationCode") WHERE ("InvitationCode" IS NOT NULL);


--
-- Name: IX_Plan_ParentPlanId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_Plan_ParentPlanId" ON plan."Plan" USING btree ("ParentPlanId");


--
-- Name: IX_RecipeDietJudgedHold_LoadedAt; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_RecipeDietJudgedHold_LoadedAt" ON plan."RecipeDietJudgedHold" USING btree ("LoadedAt");


--
-- Name: IX_RecipeDietJudgedHold_RecipeId_RestrictionTypeId; Type: INDEX; Schema: plan; Owner: -
--

CREATE UNIQUE INDEX "IX_RecipeDietJudgedHold_RecipeId_RestrictionTypeId" ON plan."RecipeDietJudgedHold" USING btree ("RecipeId", "RestrictionTypeId");


--
-- Name: IX_RecipeDietReading_ReadAt; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_RecipeDietReading_ReadAt" ON plan."RecipeDietReading" USING btree ("ReadAt");


--
-- Name: IX_RecipeDietThirdReading_ImportedAt; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_RecipeDietThirdReading_ImportedAt" ON plan."RecipeDietThirdReading" USING btree ("ImportedAt");


--
-- Name: IX_RecipeDietThirdReading_RecipeId_RestrictionTypeId; Type: INDEX; Schema: plan; Owner: -
--

CREATE UNIQUE INDEX "IX_RecipeDietThirdReading_RecipeId_RestrictionTypeId" ON plan."RecipeDietThirdReading" USING btree ("RecipeId", "RestrictionTypeId");


--
-- Name: IX_RestrictionCriterion_IngredientId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_RestrictionCriterion_IngredientId" ON plan."RestrictionCriterion" USING btree ("IngredientId");


--
-- Name: IX_RestrictionCriterion_NutrientId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_RestrictionCriterion_NutrientId" ON plan."RestrictionCriterion" USING btree ("NutrientId");


--
-- Name: IX_RestrictionCriterion_RestrictionTypeId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_RestrictionCriterion_RestrictionTypeId" ON plan."RestrictionCriterion" USING btree ("RestrictionTypeId");


--
-- Name: IX_Restriction_IngredientId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_Restriction_IngredientId" ON plan."Restriction" USING btree ("IngredientId");


--
-- Name: IX_Restriction_NutrientId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_Restriction_NutrientId" ON plan."Restriction" USING btree ("NutrientId");


--
-- Name: IX_Restriction_PersonEntityId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_Restriction_PersonEntityId" ON plan."Restriction" USING btree ("PersonEntityId");


--
-- Name: IX_Restriction_PersonId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_Restriction_PersonId" ON plan."Restriction" USING btree ("PersonId");


--
-- Name: IX_Restriction_PlanId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_Restriction_PlanId" ON plan."Restriction" USING btree ("PlanId");


--
-- Name: IX_Restriction_RestrictionTypeId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_Restriction_RestrictionTypeId" ON plan."Restriction" USING btree ("RestrictionTypeId");


--
-- Name: IX_meal_recipe_index_RecipeId; Type: INDEX; Schema: plan; Owner: -
--

CREATE INDEX "IX_meal_recipe_index_RecipeId" ON plan.meal_recipe_index USING btree ("RecipeId");


--
-- Name: IX_DataProcessingLog_PersonId; Type: INDEX; Schema: privacy; Owner: -
--

CREATE INDEX "IX_DataProcessingLog_PersonId" ON privacy."DataProcessingLog" USING btree ("PersonId");


--
-- Name: IX_PrivacyRequest_PersonId; Type: INDEX; Schema: privacy; Owner: -
--

CREATE INDEX "IX_PrivacyRequest_PersonId" ON privacy."PrivacyRequest" USING btree ("PersonId");


--
-- Name: IX_UserConsent_PersonId; Type: INDEX; Schema: privacy; Owner: -
--

CREATE INDEX "IX_UserConsent_PersonId" ON privacy."UserConsent" USING btree ("PersonId");


--
-- Name: IX_AudienceMember_AudienceId_HouseholdId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE UNIQUE INDEX "IX_AudienceMember_AudienceId_HouseholdId" ON recipe."AudienceMember" USING btree ("AudienceId", "HouseholdId");


--
-- Name: IX_AudienceMember_HouseholdId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_AudienceMember_HouseholdId" ON recipe."AudienceMember" USING btree ("HouseholdId");


--
-- Name: IX_Audience_ManagedBy; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_Audience_ManagedBy" ON recipe."Audience" USING btree ("ManagedBy");


--
-- Name: IX_Audience_OwnerPersonId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_Audience_OwnerPersonId" ON recipe."Audience" USING btree ("OwnerPersonId");


--
-- Name: IX_DishGroup_Slug; Type: INDEX; Schema: recipe; Owner: -
--

CREATE UNIQUE INDEX "IX_DishGroup_Slug" ON recipe."DishGroup" USING btree ("Slug");


--
-- Name: IX_IngredientAlias_AliasName_trgm; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_IngredientAlias_AliasName_trgm" ON recipe."IngredientAlias" USING gin ("AliasName" public.gin_trgm_ops);


--
-- Name: IX_IngredientComponent_ComponentIngredientId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_IngredientComponent_ComponentIngredientId" ON recipe."IngredientComponent" USING btree ("ComponentIngredientId");


--
-- Name: IX_IngredientComponent_IngredientId_ComponentIngredientId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE UNIQUE INDEX "IX_IngredientComponent_IngredientId_ComponentIngredientId" ON recipe."IngredientComponent" USING btree ("IngredientId", "ComponentIngredientId");


--
-- Name: IX_IngredientContents_Batch; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_IngredientContents_Batch" ON recipe."IngredientContents" USING btree ("Batch");


--
-- Name: IX_IngredientContents_HouseholdId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_IngredientContents_HouseholdId" ON recipe."IngredientContents" USING btree ("HouseholdId");


--
-- Name: IX_IngredientContents_IngredientId_HouseholdId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_IngredientContents_IngredientId_HouseholdId" ON recipe."IngredientContents" USING btree ("IngredientId", "HouseholdId");


--
-- Name: IX_IngredientContents_ReadFromId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_IngredientContents_ReadFromId" ON recipe."IngredientContents" USING btree ("ReadFromId");


--
-- Name: IX_IngredientDietFreeze_IngredientId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_IngredientDietFreeze_IngredientId" ON recipe."IngredientDietFreeze" USING btree ("IngredientId");


--
-- Name: IX_IngredientExtras_IngredientId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_IngredientExtras_IngredientId" ON recipe."IngredientExtras" USING btree ("IngredientId");


--
-- Name: IX_IngredientSubstitution_IngredientId_SubstituteIngredientId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE UNIQUE INDEX "IX_IngredientSubstitution_IngredientId_SubstituteIngredientId" ON recipe."IngredientSubstitution" USING btree ("IngredientId", "SubstituteIngredientId");


--
-- Name: IX_IngredientSubstitution_SubstituteIngredientId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_IngredientSubstitution_SubstituteIngredientId" ON recipe."IngredientSubstitution" USING btree ("SubstituteIngredientId");


--
-- Name: IX_IngredientVerification_HouseholdId_LastAskedDate; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_IngredientVerification_HouseholdId_LastAskedDate" ON recipe."IngredientVerification" USING btree ("HouseholdId", "LastAskedDate");


--
-- Name: IX_IngredientVerification_IngredientId_HouseholdId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_IngredientVerification_IngredientId_HouseholdId" ON recipe."IngredientVerification" USING btree ("IngredientId", "HouseholdId");


--
-- Name: IX_IngredientVerification_Status; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_IngredientVerification_Status" ON recipe."IngredientVerification" USING btree ("Status");


--
-- Name: IX_IngredientVerification_Upc; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_IngredientVerification_Upc" ON recipe."IngredientVerification" USING btree ("Upc") WHERE ("Upc" IS NOT NULL);


--
-- Name: IX_IngredientWordingRejection_IngredientId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_IngredientWordingRejection_IngredientId" ON recipe."IngredientWordingRejection" USING btree ("IngredientId");


--
-- Name: IX_IngredientWordingRejection_Wording; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_IngredientWordingRejection_Wording" ON recipe."IngredientWordingRejection" USING btree ("Wording");


--
-- Name: IX_IngredientWording_IngredientId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_IngredientWording_IngredientId" ON recipe."IngredientWording" USING btree ("IngredientId");


--
-- Name: IX_IngredientWording_Wording; Type: INDEX; Schema: recipe; Owner: -
--

CREATE UNIQUE INDEX "IX_IngredientWording_Wording" ON recipe."IngredientWording" USING btree ("Wording");


--
-- Name: IX_Ingredient_AuthorId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_Ingredient_AuthorId" ON recipe."Ingredient" USING btree ("AuthorId");


--
-- Name: IX_Ingredient_CurationStatusId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_Ingredient_CurationStatusId" ON recipe."Ingredient" USING btree ("CurationStatusId");


--
-- Name: IX_Ingredient_FdcId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE UNIQUE INDEX "IX_Ingredient_FdcId" ON recipe."Ingredient" USING btree ("FdcId") WHERE ("FdcId" IS NOT NULL);


--
-- Name: IX_Ingredient_FoodGroupId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_Ingredient_FoodGroupId" ON recipe."Ingredient" USING btree ("FoodGroupId") WHERE ("FoodGroupId" IS NOT NULL);


--
-- Name: IX_Ingredient_GtinUpc; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_Ingredient_GtinUpc" ON recipe."Ingredient" USING btree ("GtinUpc") WHERE ("GtinUpc" IS NOT NULL);


--
-- Name: IX_Ingredient_IsWholeFood; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_Ingredient_IsWholeFood" ON recipe."Ingredient" USING btree ("IsWholeFood") WHERE ("IsWholeFood" = true);


--
-- Name: IX_Ingredient_LabelId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_Ingredient_LabelId" ON recipe."Ingredient" USING btree ("LabelId");


--
-- Name: IX_Ingredient_Name; Type: INDEX; Schema: recipe; Owner: -
--

CREATE UNIQUE INDEX "IX_Ingredient_Name" ON recipe."Ingredient" USING btree ("Name");


--
-- Name: IX_Ingredient_NameNormalized_trgm; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_Ingredient_NameNormalized_trgm" ON recipe."Ingredient" USING gin ("NameNormalized" public.gin_trgm_ops);


--
-- Name: IX_Ingredient_Name_trgm; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_Ingredient_Name_trgm" ON recipe."Ingredient" USING gin ("Name" public.gin_trgm_ops);


--
-- Name: IX_KitchenToolSuggestionRecipe_RecipeId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_KitchenToolSuggestionRecipe_RecipeId" ON recipe."KitchenToolSuggestionRecipe" USING btree ("RecipeId");


--
-- Name: IX_KitchenToolSuggestionRecipe_SuggestionId_RecipeId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE UNIQUE INDEX "IX_KitchenToolSuggestionRecipe_SuggestionId_RecipeId" ON recipe."KitchenToolSuggestionRecipe" USING btree ("SuggestionId", "RecipeId");


--
-- Name: IX_KitchenToolSuggestion_MergedIntoId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_KitchenToolSuggestion_MergedIntoId" ON recipe."KitchenToolSuggestion" USING btree ("MergedIntoId");


--
-- Name: IX_KitchenToolSuggestion_Name; Type: INDEX; Schema: recipe; Owner: -
--

CREATE UNIQUE INDEX "IX_KitchenToolSuggestion_Name" ON recipe."KitchenToolSuggestion" USING btree ("Name");


--
-- Name: IX_KitchenToolSuggestion_Status_SeenCount; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_KitchenToolSuggestion_Status_SeenCount" ON recipe."KitchenToolSuggestion" USING btree ("Status", "SeenCount");


--
-- Name: IX_KitchenToolSuggestion_ToolId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_KitchenToolSuggestion_ToolId" ON recipe."KitchenToolSuggestion" USING btree ("ToolId");


--
-- Name: IX_LineGuardHold_Reason_Origin; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_LineGuardHold_Reason_Origin" ON recipe."LineGuardHold" USING btree ("Reason", "Origin") WHERE ("ResolvedAt" IS NULL);


--
-- Name: IX_LineGuardHold_RecipeId_IngredientId_SortOrder_Origin; Type: INDEX; Schema: recipe; Owner: -
--

CREATE UNIQUE INDEX "IX_LineGuardHold_RecipeId_IngredientId_SortOrder_Origin" ON recipe."LineGuardHold" USING btree ("RecipeId", "IngredientId", "SortOrder", "Origin") WHERE ("ResolvedAt" IS NULL);


--
-- Name: IX_RecipeAsset_RecipeId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeAsset_RecipeId" ON recipe."RecipeAsset" USING btree ("RecipeId");


--
-- Name: IX_RecipeAudience_AudienceId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeAudience_AudienceId" ON recipe."RecipeAudience" USING btree ("AudienceId");


--
-- Name: IX_RecipeAudience_RecipeId_AudienceId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE UNIQUE INDEX "IX_RecipeAudience_RecipeId_AudienceId" ON recipe."RecipeAudience" USING btree ("RecipeId", "AudienceId");


--
-- Name: IX_RecipeAugmentation_CurationStatusId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeAugmentation_CurationStatusId" ON recipe."RecipeAugmentation" USING btree ("CurationStatusId");


--
-- Name: IX_RecipeAugmentation_IngredientId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeAugmentation_IngredientId" ON recipe."RecipeAugmentation" USING btree ("IngredientId");


--
-- Name: IX_RecipeAugmentation_MeasurementId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeAugmentation_MeasurementId" ON recipe."RecipeAugmentation" USING btree ("MeasurementId");


--
-- Name: IX_RecipeAugmentation_RecipeId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeAugmentation_RecipeId" ON recipe."RecipeAugmentation" USING btree ("RecipeId");


--
-- Name: IX_RecipeAugmentation_RecipeId_IngredientId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE UNIQUE INDEX "IX_RecipeAugmentation_RecipeId_IngredientId" ON recipe."RecipeAugmentation" USING btree ("RecipeId", "IngredientId");


--
-- Name: IX_RecipeCategory_CategoryEntityId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeCategory_CategoryEntityId" ON recipe."RecipeCategory" USING btree ("CategoryEntityId");


--
-- Name: IX_RecipeCategory_CategoryId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeCategory_CategoryId" ON recipe."RecipeCategory" USING btree ("CategoryId");


--
-- Name: IX_RecipeCategory_RecipeId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeCategory_RecipeId" ON recipe."RecipeCategory" USING btree ("RecipeId");


--
-- Name: IX_RecipeComment_AuthorId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeComment_AuthorId" ON recipe."RecipeComment" USING btree ("AuthorId");


--
-- Name: IX_RecipeComment_RecipeId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeComment_RecipeId" ON recipe."RecipeComment" USING btree ("RecipeId");


--
-- Name: IX_RecipeImageCandidate_RecipeId_SourceKey_SourceId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE UNIQUE INDEX "IX_RecipeImageCandidate_RecipeId_SourceKey_SourceId" ON recipe."RecipeImageCandidate" USING btree ("RecipeId", "SourceKey", "SourceId");


--
-- Name: IX_RecipeImageCandidate_Status; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeImageCandidate_Status" ON recipe."RecipeImageCandidate" USING btree ("Status");


--
-- Name: IX_RecipeIngredient_IngredientEntityId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeIngredient_IngredientEntityId" ON recipe."RecipeIngredient" USING btree ("IngredientEntityId");


--
-- Name: IX_RecipeIngredient_IngredientId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeIngredient_IngredientId" ON recipe."RecipeIngredient" USING btree ("IngredientId");


--
-- Name: IX_RecipeIngredient_MeasurementId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeIngredient_MeasurementId" ON recipe."RecipeIngredient" USING btree ("MeasurementId");


--
-- Name: IX_RecipeNote_AuthorId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeNote_AuthorId" ON recipe."RecipeNote" USING btree ("AuthorId");


--
-- Name: IX_RecipeNote_RecipeId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeNote_RecipeId" ON recipe."RecipeNote" USING btree ("RecipeId");


--
-- Name: IX_RecipeNutrition_NutrientId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeNutrition_NutrientId" ON recipe."RecipeNutrition" USING btree ("NutrientId");


--
-- Name: IX_RecipeNutrition_RecipeId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeNutrition_RecipeId" ON recipe."RecipeNutrition" USING btree ("RecipeId");


--
-- Name: IX_RecipePurgeWording_KeyHash; Type: INDEX; Schema: recipe; Owner: -
--

CREATE UNIQUE INDEX "IX_RecipePurgeWording_KeyHash" ON recipe."RecipePurgeWording" USING btree ("KeyHash");


--
-- Name: IX_RecipeRating_RaterId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeRating_RaterId" ON recipe."RecipeRating" USING btree ("RaterId");


--
-- Name: IX_RecipeRating_RecipeId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeRating_RecipeId" ON recipe."RecipeRating" USING btree ("RecipeId");


--
-- Name: IX_RecipeRemovalRun_Kind_Stamp; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeRemovalRun_Kind_Stamp" ON recipe."RecipeRemovalRun" USING btree ("Kind", "Stamp");


--
-- Name: IX_RecipeRemoval_RecipeId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeRemoval_RecipeId" ON recipe."RecipeRemoval" USING btree ("RecipeId");


--
-- Name: IX_RecipeRemoval_RunId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeRemoval_RunId" ON recipe."RecipeRemoval" USING btree ("RunId");


--
-- Name: IX_RecipeRemoval_ScrapingSourceId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeRemoval_ScrapingSourceId" ON recipe."RecipeRemoval" USING btree ("ScrapingSourceId");


--
-- Name: IX_RecipeRemoval_UrlKey; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeRemoval_UrlKey" ON recipe."RecipeRemoval" USING btree ("UrlKey");


--
-- Name: IX_RecipeReprocessJournal_BatchId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeReprocessJournal_BatchId" ON recipe."RecipeReprocessJournal" USING btree ("BatchId");


--
-- Name: IX_RecipeReprocessJournal_CreatedDate; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeReprocessJournal_CreatedDate" ON recipe."RecipeReprocessJournal" USING btree ("CreatedDate");


--
-- Name: IX_RecipeReprocessJournal_RecipeId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeReprocessJournal_RecipeId" ON recipe."RecipeReprocessJournal" USING btree ("RecipeId");


--
-- Name: IX_RecipeSettings_RecipeId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeSettings_RecipeId" ON recipe."RecipeSettings" USING btree ("RecipeId");


--
-- Name: IX_RecipeShareToken_RecipeId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeShareToken_RecipeId" ON recipe."RecipeShareToken" USING btree ("RecipeId");


--
-- Name: IX_RecipeSoundness_RecipeId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE UNIQUE INDEX "IX_RecipeSoundness_RecipeId" ON recipe."RecipeSoundness" USING btree ("RecipeId");


--
-- Name: IX_RecipeSoundness_Verdict_ClassKey; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeSoundness_Verdict_ClassKey" ON recipe."RecipeSoundness" USING btree ("Verdict", "ClassKey");


--
-- Name: IX_RecipeSourceEra_SourceAttribution; Type: INDEX; Schema: recipe; Owner: -
--

CREATE UNIQUE INDEX "IX_RecipeSourceEra_SourceAttribution" ON recipe."RecipeSourceEra" USING btree ("SourceAttribution");


--
-- Name: IX_RecipeStep_StepTypeId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeStep_StepTypeId" ON recipe."RecipeStep" USING btree ("StepTypeId");


--
-- Name: IX_RecipeSubstitutionStepEffect_RecipeSubstitutionId_StepNumber; Type: INDEX; Schema: recipe; Owner: -
--

CREATE UNIQUE INDEX "IX_RecipeSubstitutionStepEffect_RecipeSubstitutionId_StepNumber" ON recipe."RecipeSubstitutionStepEffect" USING btree ("RecipeSubstitutionId", "StepNumber");


--
-- Name: IX_RecipeSubstitution_CurationStatusId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeSubstitution_CurationStatusId" ON recipe."RecipeSubstitution" USING btree ("CurationStatusId");


--
-- Name: IX_RecipeSubstitution_IngredientId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeSubstitution_IngredientId" ON recipe."RecipeSubstitution" USING btree ("IngredientId");


--
-- Name: IX_RecipeSubstitution_RecipeId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeSubstitution_RecipeId" ON recipe."RecipeSubstitution" USING btree ("RecipeId");


--
-- Name: IX_RecipeSubstitution_RecipeId_IngredientId_SubstituteIngredie~; Type: INDEX; Schema: recipe; Owner: -
--

CREATE UNIQUE INDEX "IX_RecipeSubstitution_RecipeId_IngredientId_SubstituteIngredie~" ON recipe."RecipeSubstitution" USING btree ("RecipeId", "IngredientId", "SubstituteIngredientId");


--
-- Name: IX_RecipeSubstitution_SubstituteIngredientId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeSubstitution_SubstituteIngredientId" ON recipe."RecipeSubstitution" USING btree ("SubstituteIngredientId");


--
-- Name: IX_RecipeSubstitution_SubstituteMeasurementId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeSubstitution_SubstituteMeasurementId" ON recipe."RecipeSubstitution" USING btree ("SubstituteMeasurementId");


--
-- Name: IX_RecipeTag_RecipeId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeTag_RecipeId" ON recipe."RecipeTag" USING btree ("RecipeId");


--
-- Name: IX_RecipeTag_TagEntityId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeTag_TagEntityId" ON recipe."RecipeTag" USING btree ("TagEntityId");


--
-- Name: IX_RecipeTag_TagId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeTag_TagId" ON recipe."RecipeTag" USING btree ("TagId");


--
-- Name: IX_RecipeTimelineEvent_ActorId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeTimelineEvent_ActorId" ON recipe."RecipeTimelineEvent" USING btree ("ActorId");


--
-- Name: IX_RecipeTimelineEvent_EventTypeId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeTimelineEvent_EventTypeId" ON recipe."RecipeTimelineEvent" USING btree ("EventTypeId");


--
-- Name: IX_RecipeTimelineEvent_RecipeId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeTimelineEvent_RecipeId" ON recipe."RecipeTimelineEvent" USING btree ("RecipeId");


--
-- Name: IX_RecipeTool_RecipeId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeTool_RecipeId" ON recipe."RecipeTool" USING btree ("RecipeId");


--
-- Name: IX_RecipeTool_ToolId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeTool_ToolId" ON recipe."RecipeTool" USING btree ("ToolId");


--
-- Name: IX_RecipeVariationItem_IngredientId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeVariationItem_IngredientId" ON recipe."RecipeVariationItem" USING btree ("IngredientId");


--
-- Name: IX_RecipeVariationItem_MeasurementId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeVariationItem_MeasurementId" ON recipe."RecipeVariationItem" USING btree ("MeasurementId");


--
-- Name: IX_RecipeVariationItem_RecipeVariationId_IngredientId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE UNIQUE INDEX "IX_RecipeVariationItem_RecipeVariationId_IngredientId" ON recipe."RecipeVariationItem" USING btree ("RecipeVariationId", "IngredientId");


--
-- Name: IX_RecipeVariationItem_SubstituteIngredientId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeVariationItem_SubstituteIngredientId" ON recipe."RecipeVariationItem" USING btree ("SubstituteIngredientId");


--
-- Name: IX_RecipeVariation_PersonId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_RecipeVariation_PersonId" ON recipe."RecipeVariation" USING btree ("PersonId");


--
-- Name: IX_RecipeVariation_RecipeId_PersonId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE UNIQUE INDEX "IX_RecipeVariation_RecipeId_PersonId" ON recipe."RecipeVariation" USING btree ("RecipeId", "PersonId");


--
-- Name: IX_Recipe_AuthorId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_Recipe_AuthorId" ON recipe."Recipe" USING btree ("AuthorId");


--
-- Name: IX_Recipe_CurationStatusId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_Recipe_CurationStatusId" ON recipe."Recipe" USING btree ("CurationStatusId");


--
-- Name: IX_Recipe_DishGroupId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_Recipe_DishGroupId" ON recipe."Recipe" USING btree ("DishGroupId");


--
-- Name: IX_Recipe_ParentRecipeId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_Recipe_ParentRecipeId" ON recipe."Recipe" USING btree ("ParentRecipeId");


--
-- Name: IX_Recipe_ServingQuantityMeasurementId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_Recipe_ServingQuantityMeasurementId" ON recipe."Recipe" USING btree ("ServingQuantityMeasurementId");


--
-- Name: IX_Recipe_SourceWithheldById; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_Recipe_SourceWithheldById" ON recipe."Recipe" USING btree ("SourceWithheldById") WHERE ("SourceWithheldById" IS NOT NULL);


--
-- Name: IX_Recipe_ToolsUntagged; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_Recipe_ToolsUntagged" ON recipe."Recipe" USING btree ("Id") WHERE ("ToolsTaggedAt" IS NULL);


--
-- Name: IX_Recipe_Visibility; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_Recipe_Visibility" ON recipe."Recipe" USING btree ("Visibility");


--
-- Name: IX_ReprocessCandidate_Outcome_Priority; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_ReprocessCandidate_Outcome_Priority" ON recipe."ReprocessCandidate" USING btree ("Outcome", "Priority");


--
-- Name: IX_ReprocessCandidate_RecipeId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE UNIQUE INDEX "IX_ReprocessCandidate_RecipeId" ON recipe."ReprocessCandidate" USING btree ("RecipeId");


--
-- Name: IX_ScrapedDocument_RecipeId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_ScrapedDocument_RecipeId" ON recipe."ScrapedDocument" USING btree ("RecipeId");


--
-- Name: IX_ScrapingSource_Domain; Type: INDEX; Schema: recipe; Owner: -
--

CREATE UNIQUE INDEX "IX_ScrapingSource_Domain" ON recipe."ScrapingSource" USING btree ("Domain");


--
-- Name: IX_ScrapingSource_RequestedByPersonId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_ScrapingSource_RequestedByPersonId" ON recipe."ScrapingSource" USING btree ("RequestedByPersonId");


--
-- Name: IX_ScrapingSource_ReviewedByPersonId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_ScrapingSource_ReviewedByPersonId" ON recipe."ScrapingSource" USING btree ("ReviewedByPersonId");


--
-- Name: IX_SourceCandidate_Domain; Type: INDEX; Schema: recipe; Owner: -
--

CREATE UNIQUE INDEX "IX_SourceCandidate_Domain" ON recipe."SourceCandidate" USING btree ("Domain");


--
-- Name: IX_SourceCandidate_State; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_SourceCandidate_State" ON recipe."SourceCandidate" USING btree ("State");


--
-- Name: IX_SourceCheck_Domain_StartedUtc; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_SourceCheck_Domain_StartedUtc" ON recipe."SourceCheck" USING btree ("Domain", "StartedUtc");


--
-- Name: IX_SourceCheck_StartedUtc; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_SourceCheck_StartedUtc" ON recipe."SourceCheck" USING btree ("StartedUtc");


--
-- Name: IX_SourceDiscoveryRun_StartedUtc; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_SourceDiscoveryRun_StartedUtc" ON recipe."SourceDiscoveryRun" USING btree ("StartedUtc");


--
-- Name: IX_SourceRefusingHost_Host; Type: INDEX; Schema: recipe; Owner: -
--

CREATE UNIQUE INDEX "IX_SourceRefusingHost_Host" ON recipe."SourceRefusingHost" USING btree ("Host");


--
-- Name: IX_SourceRightsRecord_Host; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_SourceRightsRecord_Host" ON recipe."SourceRightsRecord" USING btree ("Host");


--
-- Name: IX_WordingLexicon_Batch; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_WordingLexicon_Batch" ON recipe."WordingLexicon" USING btree ("Batch");


--
-- Name: IX_WordingLexicon_Term; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_WordingLexicon_Term" ON recipe."WordingLexicon" USING btree ("Term");


--
-- Name: IX_recipe_type_index_RecipeTypeId; Type: INDEX; Schema: recipe; Owner: -
--

CREATE INDEX "IX_recipe_type_index_RecipeTypeId" ON recipe.recipe_type_index USING btree ("RecipeTypeId");


--
-- Name: IX_ReferenceIndex_GroupId; Type: INDEX; Schema: reference; Owner: -
--

CREATE INDEX "IX_ReferenceIndex_GroupId" ON reference."ReferenceIndex" USING btree ("GroupId");


--
-- Name: IX_GroceryConnection_PersonId_Provider; Type: INDEX; Schema: shopping; Owner: -
--

CREATE UNIQUE INDEX "IX_GroceryConnection_PersonId_Provider" ON shopping."GroceryConnection" USING btree ("PersonId", "Provider");


--
-- Name: IX_HouseholdShoppingCheck_CheckedByPersonId; Type: INDEX; Schema: shopping; Owner: -
--

CREATE INDEX "IX_HouseholdShoppingCheck_CheckedByPersonId" ON shopping."HouseholdShoppingCheck" USING btree ("CheckedByPersonId");


--
-- Name: IX_HouseholdShoppingCheck_HouseholdId_Checked; Type: INDEX; Schema: shopping; Owner: -
--

CREATE INDEX "IX_HouseholdShoppingCheck_HouseholdId_Checked" ON shopping."HouseholdShoppingCheck" USING btree ("HouseholdId", "Checked");


--
-- Name: IX_HouseholdShoppingCheck_HouseholdId_ItemKey; Type: INDEX; Schema: shopping; Owner: -
--

CREATE UNIQUE INDEX "IX_HouseholdShoppingCheck_HouseholdId_ItemKey" ON shopping."HouseholdShoppingCheck" USING btree ("HouseholdId", "ItemKey");


--
-- Name: IX_HouseholdShoppingItem_CheckedByPersonId; Type: INDEX; Schema: shopping; Owner: -
--

CREATE INDEX "IX_HouseholdShoppingItem_CheckedByPersonId" ON shopping."HouseholdShoppingItem" USING btree ("CheckedByPersonId");


--
-- Name: IX_HouseholdShoppingItem_HouseholdId; Type: INDEX; Schema: shopping; Owner: -
--

CREATE INDEX "IX_HouseholdShoppingItem_HouseholdId" ON shopping."HouseholdShoppingItem" USING btree ("HouseholdId");


--
-- Name: IX_HouseholdShoppingItem_IngredientId; Type: INDEX; Schema: shopping; Owner: -
--

CREATE INDEX "IX_HouseholdShoppingItem_IngredientId" ON shopping."HouseholdShoppingItem" USING btree ("IngredientId") WHERE ("IngredientId" IS NOT NULL);


--
-- Name: IX_PantryItem_HouseholdId; Type: INDEX; Schema: shopping; Owner: -
--

CREATE INDEX "IX_PantryItem_HouseholdId" ON shopping."PantryItem" USING btree ("HouseholdId");


--
-- Name: IX_PantryItem_IngredientId; Type: INDEX; Schema: shopping; Owner: -
--

CREATE INDEX "IX_PantryItem_IngredientId" ON shopping."PantryItem" USING btree ("IngredientId");


--
-- Name: IX_PantryItem_ItemStatusTypeId; Type: INDEX; Schema: shopping; Owner: -
--

CREATE INDEX "IX_PantryItem_ItemStatusTypeId" ON shopping."PantryItem" USING btree ("ItemStatusTypeId");


--
-- Name: IX_PantryItem_MeasurementId; Type: INDEX; Schema: shopping; Owner: -
--

CREATE INDEX "IX_PantryItem_MeasurementId" ON shopping."PantryItem" USING btree ("MeasurementId");


--
-- Name: IX_PantryItem_PlanId; Type: INDEX; Schema: shopping; Owner: -
--

CREATE INDEX "IX_PantryItem_PlanId" ON shopping."PantryItem" USING btree ("PlanId");


--
-- Name: IX_PantryItem_ShoppingTripId; Type: INDEX; Schema: shopping; Owner: -
--

CREATE INDEX "IX_PantryItem_ShoppingTripId" ON shopping."PantryItem" USING btree ("ShoppingTripId");


--
-- Name: IX_ShoppingListCategory_HouseholdId; Type: INDEX; Schema: shopping; Owner: -
--

CREATE INDEX "IX_ShoppingListCategory_HouseholdId" ON shopping."ShoppingListCategory" USING btree ("HouseholdId");


--
-- Name: IX_ShoppingListItem_CategoryId; Type: INDEX; Schema: shopping; Owner: -
--

CREATE INDEX "IX_ShoppingListItem_CategoryId" ON shopping."ShoppingListItem" USING btree ("CategoryId");


--
-- Name: IX_ShoppingListItem_IngredientId; Type: INDEX; Schema: shopping; Owner: -
--

CREATE INDEX "IX_ShoppingListItem_IngredientId" ON shopping."ShoppingListItem" USING btree ("IngredientId");


--
-- Name: IX_ShoppingListItem_MeasurementId; Type: INDEX; Schema: shopping; Owner: -
--

CREATE INDEX "IX_ShoppingListItem_MeasurementId" ON shopping."ShoppingListItem" USING btree ("MeasurementId");


--
-- Name: IX_ShoppingListItem_RecipeId; Type: INDEX; Schema: shopping; Owner: -
--

CREATE INDEX "IX_ShoppingListItem_RecipeId" ON shopping."ShoppingListItem" USING btree ("RecipeId");


--
-- Name: IX_ShoppingListItem_ShoppingListId; Type: INDEX; Schema: shopping; Owner: -
--

CREATE INDEX "IX_ShoppingListItem_ShoppingListId" ON shopping."ShoppingListItem" USING btree ("ShoppingListId");


--
-- Name: IX_ShoppingListLabel_LabelId; Type: INDEX; Schema: shopping; Owner: -
--

CREATE INDEX "IX_ShoppingListLabel_LabelId" ON shopping."ShoppingListLabel" USING btree ("LabelId");


--
-- Name: IX_ShoppingListLabel_ShoppingListId; Type: INDEX; Schema: shopping; Owner: -
--

CREATE INDEX "IX_ShoppingListLabel_ShoppingListId" ON shopping."ShoppingListLabel" USING btree ("ShoppingListId");


--
-- Name: IX_ShoppingListShares_PersonId; Type: INDEX; Schema: shopping; Owner: -
--

CREATE INDEX "IX_ShoppingListShares_PersonId" ON shopping."ShoppingListShares" USING btree ("PersonId");


--
-- Name: IX_ShoppingListShares_ShoppingListId; Type: INDEX; Schema: shopping; Owner: -
--

CREATE INDEX "IX_ShoppingListShares_ShoppingListId" ON shopping."ShoppingListShares" USING btree ("ShoppingListId");


--
-- Name: IX_ShoppingList_AuthorId; Type: INDEX; Schema: shopping; Owner: -
--

CREATE INDEX "IX_ShoppingList_AuthorId" ON shopping."ShoppingList" USING btree ("AuthorId");


--
-- Name: IX_ShoppingList_HouseholdId; Type: INDEX; Schema: shopping; Owner: -
--

CREATE INDEX "IX_ShoppingList_HouseholdId" ON shopping."ShoppingList" USING btree ("HouseholdId");


--
-- Name: IX_ShoppingList_ShoppingListGroupId; Type: INDEX; Schema: shopping; Owner: -
--

CREATE INDEX "IX_ShoppingList_ShoppingListGroupId" ON shopping."ShoppingList" USING btree ("ShoppingListGroupId");


--
-- Name: IX_ShoppingPreference_PersonId; Type: INDEX; Schema: shopping; Owner: -
--

CREATE INDEX "IX_ShoppingPreference_PersonId" ON shopping."ShoppingPreference" USING btree ("PersonId");


--
-- Name: IX_ShoppingTrip_PersonId; Type: INDEX; Schema: shopping; Owner: -
--

CREATE INDEX "IX_ShoppingTrip_PersonId" ON shopping."ShoppingTrip" USING btree ("PersonId");


--
-- Name: IX_ShoppingTrip_StatusId; Type: INDEX; Schema: shopping; Owner: -
--

CREATE INDEX "IX_ShoppingTrip_StatusId" ON shopping."ShoppingTrip" USING btree ("StatusId");


--
-- Name: IX_shopping_trip_meal_index_MealId; Type: INDEX; Schema: shopping; Owner: -
--

CREATE INDEX "IX_shopping_trip_meal_index_MealId" ON shopping.shopping_trip_meal_index USING btree ("MealId");


--
-- Name: PlatformFeature DietGateFeaturesDeleted; Type: TRIGGER; Schema: auth; Owner: -
--

CREATE TRIGGER "DietGateFeaturesDeleted" AFTER DELETE ON auth."PlatformFeature" REFERENCING OLD TABLE AS old_rows FOR EACH STATEMENT EXECUTE FUNCTION plan."DietGateFeaturesWritten"();


--
-- Name: PlatformFeature DietGateFeaturesInserted; Type: TRIGGER; Schema: auth; Owner: -
--

CREATE TRIGGER "DietGateFeaturesInserted" AFTER INSERT ON auth."PlatformFeature" REFERENCING NEW TABLE AS new_rows FOR EACH STATEMENT EXECUTE FUNCTION plan."DietGateFeaturesWritten"();


--
-- Name: PlatformFeature DietGateFeaturesUpdated; Type: TRIGGER; Schema: auth; Owner: -
--

CREATE TRIGGER "DietGateFeaturesUpdated" AFTER UPDATE ON auth."PlatformFeature" REFERENCING OLD TABLE AS old_rows NEW TABLE AS new_rows FOR EACH STATEMENT EXECUTE FUNCTION plan."DietGateFeaturesWritten"();


--
-- Name: FoodCatalogProposal DietGateProposalsDeleted; Type: TRIGGER; Schema: curation; Owner: -
--

CREATE TRIGGER "DietGateProposalsDeleted" AFTER DELETE ON curation."FoodCatalogProposal" REFERENCING OLD TABLE AS old_rows FOR EACH STATEMENT EXECUTE FUNCTION plan."DietGateProposalsWritten"();


--
-- Name: FoodCatalogProposal DietGateProposalsInserted; Type: TRIGGER; Schema: curation; Owner: -
--

CREATE TRIGGER "DietGateProposalsInserted" AFTER INSERT ON curation."FoodCatalogProposal" REFERENCING NEW TABLE AS new_rows FOR EACH STATEMENT EXECUTE FUNCTION plan."DietGateProposalsWritten"();


--
-- Name: FoodCatalogProposal DietGateProposalsUpdated; Type: TRIGGER; Schema: curation; Owner: -
--

CREATE TRIGGER "DietGateProposalsUpdated" AFTER UPDATE ON curation."FoodCatalogProposal" REFERENCING OLD TABLE AS old_rows NEW TABLE AS new_rows FOR EACH STATEMENT EXECUTE FUNCTION plan."DietGateProposalsWritten"();


--
-- Name: Measurement DietGateUnitsDeleted; Type: TRIGGER; Schema: measurement; Owner: -
--

CREATE TRIGGER "DietGateUnitsDeleted" AFTER DELETE ON measurement."Measurement" REFERENCING OLD TABLE AS old_rows FOR EACH STATEMENT EXECUTE FUNCTION plan."DietGateUnitsWritten"();


--
-- Name: Measurement DietGateUnitsUpdated; Type: TRIGGER; Schema: measurement; Owner: -
--

CREATE TRIGGER "DietGateUnitsUpdated" AFTER UPDATE ON measurement."Measurement" REFERENCING OLD TABLE AS old_rows NEW TABLE AS new_rows FOR EACH STATEMENT EXECUTE FUNCTION plan."DietGateUnitsWritten"();


--
-- Name: Nutrient DietGateNutrientNamesWritten; Type: TRIGGER; Schema: nutrient; Owner: -
--

CREATE TRIGGER "DietGateNutrientNamesWritten" AFTER DELETE OR UPDATE ON nutrient."Nutrient" FOR EACH STATEMENT EXECUTE FUNCTION plan."DietGateCriteriaWritten"();


--
-- Name: IngredientNutrient DietGateNutrientsDeleted; Type: TRIGGER; Schema: nutrient; Owner: -
--

CREATE TRIGGER "DietGateNutrientsDeleted" AFTER DELETE ON nutrient."IngredientNutrient" REFERENCING OLD TABLE AS old_rows FOR EACH STATEMENT EXECUTE FUNCTION plan."DietGateNutrientsWritten"();


--
-- Name: IngredientNutrient DietGateNutrientsInserted; Type: TRIGGER; Schema: nutrient; Owner: -
--

CREATE TRIGGER "DietGateNutrientsInserted" AFTER INSERT ON nutrient."IngredientNutrient" REFERENCING NEW TABLE AS new_rows FOR EACH STATEMENT EXECUTE FUNCTION plan."DietGateNutrientsWritten"();


--
-- Name: IngredientNutrient DietGateNutrientsUpdated; Type: TRIGGER; Schema: nutrient; Owner: -
--

CREATE TRIGGER "DietGateNutrientsUpdated" AFTER UPDATE ON nutrient."IngredientNutrient" REFERENCING OLD TABLE AS old_rows NEW TABLE AS new_rows FOR EACH STATEMENT EXECUTE FUNCTION plan."DietGateNutrientsWritten"();


--
-- Name: RestrictionCriterion DietGateCriteriaWritten; Type: TRIGGER; Schema: plan; Owner: -
--

CREATE TRIGGER "DietGateCriteriaWritten" AFTER INSERT OR DELETE OR UPDATE ON plan."RestrictionCriterion" FOR EACH STATEMENT EXECUTE FUNCTION plan."DietGateCriteriaWritten"();


--
-- Name: RecipeDietJudgedHold DietGateJudgedHoldsDeleted; Type: TRIGGER; Schema: plan; Owner: -
--

CREATE TRIGGER "DietGateJudgedHoldsDeleted" AFTER DELETE ON plan."RecipeDietJudgedHold" REFERENCING OLD TABLE AS old_rows FOR EACH STATEMENT EXECUTE FUNCTION plan."DietGateJudgedHoldsWritten"();


--
-- Name: RecipeDietJudgedHold DietGateJudgedHoldsInserted; Type: TRIGGER; Schema: plan; Owner: -
--

CREATE TRIGGER "DietGateJudgedHoldsInserted" AFTER INSERT ON plan."RecipeDietJudgedHold" REFERENCING NEW TABLE AS new_rows FOR EACH STATEMENT EXECUTE FUNCTION plan."DietGateJudgedHoldsWritten"();


--
-- Name: RecipeDietJudgedHold DietGateJudgedHoldsUpdated; Type: TRIGGER; Schema: plan; Owner: -
--

CREATE TRIGGER "DietGateJudgedHoldsUpdated" AFTER UPDATE ON plan."RecipeDietJudgedHold" REFERENCING OLD TABLE AS old_rows NEW TABLE AS new_rows FOR EACH STATEMENT EXECUTE FUNCTION plan."DietGateJudgedHoldsWritten"();


--
-- Name: RecipeDietReading DietGateReadingsDeleted; Type: TRIGGER; Schema: plan; Owner: -
--

CREATE TRIGGER "DietGateReadingsDeleted" AFTER DELETE ON plan."RecipeDietReading" REFERENCING OLD TABLE AS old_rows FOR EACH STATEMENT EXECUTE FUNCTION plan."DietGateReadingsWritten"();


--
-- Name: RecipeDietReading DietGateReadingsInserted; Type: TRIGGER; Schema: plan; Owner: -
--

CREATE TRIGGER "DietGateReadingsInserted" AFTER INSERT ON plan."RecipeDietReading" REFERENCING NEW TABLE AS new_rows FOR EACH STATEMENT EXECUTE FUNCTION plan."DietGateReadingsWritten"();


--
-- Name: RecipeDietReading DietGateReadingsUpdated; Type: TRIGGER; Schema: plan; Owner: -
--

CREATE TRIGGER "DietGateReadingsUpdated" AFTER UPDATE ON plan."RecipeDietReading" REFERENCING OLD TABLE AS old_rows NEW TABLE AS new_rows FOR EACH STATEMENT EXECUTE FUNCTION plan."DietGateReadingsWritten"();


--
-- Name: RecipeDietThirdReading DietGateThirdReadingsDeleted; Type: TRIGGER; Schema: plan; Owner: -
--

CREATE TRIGGER "DietGateThirdReadingsDeleted" AFTER DELETE ON plan."RecipeDietThirdReading" REFERENCING OLD TABLE AS old_rows FOR EACH STATEMENT EXECUTE FUNCTION plan."DietGateThirdReadingsWritten"();


--
-- Name: RecipeDietThirdReading DietGateThirdReadingsInserted; Type: TRIGGER; Schema: plan; Owner: -
--

CREATE TRIGGER "DietGateThirdReadingsInserted" AFTER INSERT ON plan."RecipeDietThirdReading" REFERENCING NEW TABLE AS new_rows FOR EACH STATEMENT EXECUTE FUNCTION plan."DietGateThirdReadingsWritten"();


--
-- Name: RecipeDietThirdReading DietGateThirdReadingsUpdated; Type: TRIGGER; Schema: plan; Owner: -
--

CREATE TRIGGER "DietGateThirdReadingsUpdated" AFTER UPDATE ON plan."RecipeDietThirdReading" REFERENCING OLD TABLE AS old_rows NEW TABLE AS new_rows FOR EACH STATEMENT EXECUTE FUNCTION plan."DietGateThirdReadingsWritten"();


--
-- Name: IngredientAlias DietGateAliasesDeleted; Type: TRIGGER; Schema: recipe; Owner: -
--

CREATE TRIGGER "DietGateAliasesDeleted" AFTER DELETE ON recipe."IngredientAlias" REFERENCING OLD TABLE AS old_rows FOR EACH STATEMENT EXECUTE FUNCTION plan."DietGateAliasesWritten"();


--
-- Name: IngredientAlias DietGateAliasesInserted; Type: TRIGGER; Schema: recipe; Owner: -
--

CREATE TRIGGER "DietGateAliasesInserted" AFTER INSERT ON recipe."IngredientAlias" REFERENCING NEW TABLE AS new_rows FOR EACH STATEMENT EXECUTE FUNCTION plan."DietGateAliasesWritten"();


--
-- Name: IngredientAlias DietGateAliasesUpdated; Type: TRIGGER; Schema: recipe; Owner: -
--

CREATE TRIGGER "DietGateAliasesUpdated" AFTER UPDATE ON recipe."IngredientAlias" REFERENCING OLD TABLE AS old_rows NEW TABLE AS new_rows FOR EACH STATEMENT EXECUTE FUNCTION plan."DietGateAliasesWritten"();


--
-- Name: Ingredient DietGateFoodsDeleted; Type: TRIGGER; Schema: recipe; Owner: -
--

CREATE TRIGGER "DietGateFoodsDeleted" AFTER DELETE ON recipe."Ingredient" REFERENCING OLD TABLE AS old_rows FOR EACH STATEMENT EXECUTE FUNCTION plan."DietGateFoodsWritten"();


--
-- Name: Ingredient DietGateFoodsInserted; Type: TRIGGER; Schema: recipe; Owner: -
--

CREATE TRIGGER "DietGateFoodsInserted" AFTER INSERT ON recipe."Ingredient" REFERENCING NEW TABLE AS new_rows FOR EACH STATEMENT EXECUTE FUNCTION plan."DietGateFoodsWritten"();


--
-- Name: Ingredient DietGateFoodsUpdated; Type: TRIGGER; Schema: recipe; Owner: -
--

CREATE TRIGGER "DietGateFoodsUpdated" AFTER UPDATE ON recipe."Ingredient" REFERENCING OLD TABLE AS old_rows NEW TABLE AS new_rows FOR EACH STATEMENT EXECUTE FUNCTION plan."DietGateFoodsWritten"();


--
-- Name: IngredientDietFreeze DietGateFreezesDeleted; Type: TRIGGER; Schema: recipe; Owner: -
--

CREATE TRIGGER "DietGateFreezesDeleted" AFTER DELETE ON recipe."IngredientDietFreeze" REFERENCING OLD TABLE AS old_rows FOR EACH STATEMENT EXECUTE FUNCTION plan."DietGateAliasesWritten"();


--
-- Name: IngredientDietFreeze DietGateFreezesInserted; Type: TRIGGER; Schema: recipe; Owner: -
--

CREATE TRIGGER "DietGateFreezesInserted" AFTER INSERT ON recipe."IngredientDietFreeze" REFERENCING NEW TABLE AS new_rows FOR EACH STATEMENT EXECUTE FUNCTION plan."DietGateAliasesWritten"();


--
-- Name: IngredientDietFreeze DietGateFreezesUpdated; Type: TRIGGER; Schema: recipe; Owner: -
--

CREATE TRIGGER "DietGateFreezesUpdated" AFTER UPDATE ON recipe."IngredientDietFreeze" REFERENCING OLD TABLE AS old_rows NEW TABLE AS new_rows FOR EACH STATEMENT EXECUTE FUNCTION plan."DietGateAliasesWritten"();


--
-- Name: RecipeIngredient DietGateLinesDeleted; Type: TRIGGER; Schema: recipe; Owner: -
--

CREATE TRIGGER "DietGateLinesDeleted" AFTER DELETE ON recipe."RecipeIngredient" REFERENCING OLD TABLE AS old_rows FOR EACH STATEMENT EXECUTE FUNCTION plan."DietGateLinesWritten"();


--
-- Name: RecipeIngredient DietGateLinesInserted; Type: TRIGGER; Schema: recipe; Owner: -
--

CREATE TRIGGER "DietGateLinesInserted" AFTER INSERT ON recipe."RecipeIngredient" REFERENCING NEW TABLE AS new_rows FOR EACH STATEMENT EXECUTE FUNCTION plan."DietGateLinesWritten"();


--
-- Name: RecipeIngredient DietGateLinesUpdated; Type: TRIGGER; Schema: recipe; Owner: -
--

CREATE TRIGGER "DietGateLinesUpdated" AFTER UPDATE ON recipe."RecipeIngredient" REFERENCING OLD TABLE AS old_rows NEW TABLE AS new_rows FOR EACH STATEMENT EXECUTE FUNCTION plan."DietGateLinesWritten"();


--
-- Name: Recipe DietGateRecipesUpdated; Type: TRIGGER; Schema: recipe; Owner: -
--

CREATE TRIGGER "DietGateRecipesUpdated" AFTER UPDATE ON recipe."Recipe" REFERENCING OLD TABLE AS old_rows NEW TABLE AS new_rows FOR EACH STATEMENT EXECUTE FUNCTION plan."DietGateRecipesWritten"();


--
-- Name: IngredientContents DietGateStatementsDeleted; Type: TRIGGER; Schema: recipe; Owner: -
--

CREATE TRIGGER "DietGateStatementsDeleted" AFTER DELETE ON recipe."IngredientContents" REFERENCING OLD TABLE AS old_rows FOR EACH STATEMENT EXECUTE FUNCTION plan."DietGateStatementsWritten"();


--
-- Name: IngredientContents DietGateStatementsInserted; Type: TRIGGER; Schema: recipe; Owner: -
--

CREATE TRIGGER "DietGateStatementsInserted" AFTER INSERT ON recipe."IngredientContents" REFERENCING NEW TABLE AS new_rows FOR EACH STATEMENT EXECUTE FUNCTION plan."DietGateStatementsWritten"();


--
-- Name: IngredientContents DietGateStatementsUpdated; Type: TRIGGER; Schema: recipe; Owner: -
--

CREATE TRIGGER "DietGateStatementsUpdated" AFTER UPDATE ON recipe."IngredientContents" REFERENCING OLD TABLE AS old_rows NEW TABLE AS new_rows FOR EACH STATEMENT EXECUTE FUNCTION plan."DietGateStatementsWritten"();


--
-- Name: RecipeStep DietGateStepsDeleted; Type: TRIGGER; Schema: recipe; Owner: -
--

CREATE TRIGGER "DietGateStepsDeleted" AFTER DELETE ON recipe."RecipeStep" REFERENCING OLD TABLE AS old_rows FOR EACH STATEMENT EXECUTE FUNCTION plan."DietGateStepsWritten"();


--
-- Name: RecipeStep DietGateStepsInserted; Type: TRIGGER; Schema: recipe; Owner: -
--

CREATE TRIGGER "DietGateStepsInserted" AFTER INSERT ON recipe."RecipeStep" REFERENCING NEW TABLE AS new_rows FOR EACH STATEMENT EXECUTE FUNCTION plan."DietGateStepsWritten"();


--
-- Name: RecipeStep DietGateStepsUpdated; Type: TRIGGER; Schema: recipe; Owner: -
--

CREATE TRIGGER "DietGateStepsUpdated" AFTER UPDATE ON recipe."RecipeStep" REFERENCING OLD TABLE AS old_rows NEW TABLE AS new_rows FOR EACH STATEMENT EXECUTE FUNCTION plan."DietGateStepsWritten"();


--
-- Name: IngredientWording DietGateWordingsDeleted; Type: TRIGGER; Schema: recipe; Owner: -
--

CREATE TRIGGER "DietGateWordingsDeleted" AFTER DELETE ON recipe."IngredientWording" REFERENCING OLD TABLE AS old_rows FOR EACH STATEMENT EXECUTE FUNCTION plan."DietGateWordingsWritten"();


--
-- Name: IngredientWording DietGateWordingsInserted; Type: TRIGGER; Schema: recipe; Owner: -
--

CREATE TRIGGER "DietGateWordingsInserted" AFTER INSERT ON recipe."IngredientWording" REFERENCING NEW TABLE AS new_rows FOR EACH STATEMENT EXECUTE FUNCTION plan."DietGateWordingsWritten"();


--
-- Name: IngredientWording DietGateWordingsUpdated; Type: TRIGGER; Schema: recipe; Owner: -
--

CREATE TRIGGER "DietGateWordingsUpdated" AFTER UPDATE ON recipe."IngredientWording" REFERENCING OLD TABLE AS old_rows NEW TABLE AS new_rows FOR EACH STATEMENT EXECUTE FUNCTION plan."DietGateWordingsWritten"();


--
-- Name: Reference DietGateTypeNamesWritten; Type: TRIGGER; Schema: reference; Owner: -
--

CREATE TRIGGER "DietGateTypeNamesWritten" AFTER DELETE OR UPDATE ON reference."Reference" FOR EACH STATEMENT EXECUTE FUNCTION plan."DietGateCriteriaWritten"();


--
-- Name: AuditLogEntry FK_AuditLogEntry_Person_ChangedByPersonId; Type: FK CONSTRAINT; Schema: audit; Owner: -
--

ALTER TABLE ONLY audit."AuditLogEntry"
    ADD CONSTRAINT "FK_AuditLogEntry_Person_ChangedByPersonId" FOREIGN KEY ("ChangedByPersonId") REFERENCES person."Person"("Id") ON DELETE RESTRICT;


--
-- Name: AspNetRoleClaims FK_AspNetRoleClaims_AspNetRoles_RoleId; Type: FK CONSTRAINT; Schema: auth; Owner: -
--

ALTER TABLE ONLY auth."AspNetRoleClaims"
    ADD CONSTRAINT "FK_AspNetRoleClaims_AspNetRoles_RoleId" FOREIGN KEY ("RoleId") REFERENCES auth."AspNetRoles"("Id") ON DELETE CASCADE;


--
-- Name: AspNetUserClaims FK_AspNetUserClaims_AspNetUsers_UserId; Type: FK CONSTRAINT; Schema: auth; Owner: -
--

ALTER TABLE ONLY auth."AspNetUserClaims"
    ADD CONSTRAINT "FK_AspNetUserClaims_AspNetUsers_UserId" FOREIGN KEY ("UserId") REFERENCES auth."AspNetUsers"("Id") ON DELETE CASCADE;


--
-- Name: AspNetUserLogins FK_AspNetUserLogins_AspNetUsers_UserId; Type: FK CONSTRAINT; Schema: auth; Owner: -
--

ALTER TABLE ONLY auth."AspNetUserLogins"
    ADD CONSTRAINT "FK_AspNetUserLogins_AspNetUsers_UserId" FOREIGN KEY ("UserId") REFERENCES auth."AspNetUsers"("Id") ON DELETE CASCADE;


--
-- Name: AspNetUserRoles FK_AspNetUserRoles_AspNetRoles_RoleId; Type: FK CONSTRAINT; Schema: auth; Owner: -
--

ALTER TABLE ONLY auth."AspNetUserRoles"
    ADD CONSTRAINT "FK_AspNetUserRoles_AspNetRoles_RoleId" FOREIGN KEY ("RoleId") REFERENCES auth."AspNetRoles"("Id") ON DELETE CASCADE;


--
-- Name: AspNetUserRoles FK_AspNetUserRoles_AspNetUsers_UserId; Type: FK CONSTRAINT; Schema: auth; Owner: -
--

ALTER TABLE ONLY auth."AspNetUserRoles"
    ADD CONSTRAINT "FK_AspNetUserRoles_AspNetUsers_UserId" FOREIGN KEY ("UserId") REFERENCES auth."AspNetUsers"("Id") ON DELETE CASCADE;


--
-- Name: AspNetUserTokens FK_AspNetUserTokens_AspNetUsers_UserId; Type: FK CONSTRAINT; Schema: auth; Owner: -
--

ALTER TABLE ONLY auth."AspNetUserTokens"
    ADD CONSTRAINT "FK_AspNetUserTokens_AspNetUsers_UserId" FOREIGN KEY ("UserId") REFERENCES auth."AspNetUsers"("Id") ON DELETE CASCADE;


--
-- Name: HouseholdEntityPersonEntity FK_HouseholdEntityPersonEntity_Household_HouseholdEntityId; Type: FK CONSTRAINT; Schema: auth; Owner: -
--

ALTER TABLE ONLY auth."HouseholdEntityPersonEntity"
    ADD CONSTRAINT "FK_HouseholdEntityPersonEntity_Household_HouseholdEntityId" FOREIGN KEY ("HouseholdEntityId") REFERENCES plan."Household"("Id") ON DELETE CASCADE;


--
-- Name: HouseholdEntityPersonEntity FK_HouseholdEntityPersonEntity_Person_MembersId; Type: FK CONSTRAINT; Schema: auth; Owner: -
--

ALTER TABLE ONLY auth."HouseholdEntityPersonEntity"
    ADD CONSTRAINT "FK_HouseholdEntityPersonEntity_Person_MembersId" FOREIGN KEY ("MembersId") REFERENCES person."Person"("Id") ON DELETE CASCADE;


--
-- Name: HouseholdEntityRecipeEntity FK_HouseholdEntityRecipeEntity_Household_HouseholdEntityId; Type: FK CONSTRAINT; Schema: auth; Owner: -
--

ALTER TABLE ONLY auth."HouseholdEntityRecipeEntity"
    ADD CONSTRAINT "FK_HouseholdEntityRecipeEntity_Household_HouseholdEntityId" FOREIGN KEY ("HouseholdEntityId") REFERENCES plan."Household"("Id") ON DELETE CASCADE;


--
-- Name: HouseholdEntityRecipeEntity FK_HouseholdEntityRecipeEntity_Recipe_MadeRecipesId; Type: FK CONSTRAINT; Schema: auth; Owner: -
--

ALTER TABLE ONLY auth."HouseholdEntityRecipeEntity"
    ADD CONSTRAINT "FK_HouseholdEntityRecipeEntity_Recipe_MadeRecipesId" FOREIGN KEY ("MadeRecipesId") REFERENCES recipe."Recipe"("Id") ON DELETE CASCADE;


--
-- Name: OpenIddictAuthorizations FK_OpenIddictAuthorizations_OpenIddictApplications_Application~; Type: FK CONSTRAINT; Schema: auth; Owner: -
--

ALTER TABLE ONLY auth."OpenIddictAuthorizations"
    ADD CONSTRAINT "FK_OpenIddictAuthorizations_OpenIddictApplications_Application~" FOREIGN KEY ("ApplicationId") REFERENCES auth."OpenIddictApplications"("Id");


--
-- Name: OpenIddictTokens FK_OpenIddictTokens_OpenIddictApplications_ApplicationId; Type: FK CONSTRAINT; Schema: auth; Owner: -
--

ALTER TABLE ONLY auth."OpenIddictTokens"
    ADD CONSTRAINT "FK_OpenIddictTokens_OpenIddictApplications_ApplicationId" FOREIGN KEY ("ApplicationId") REFERENCES auth."OpenIddictApplications"("Id");


--
-- Name: OpenIddictTokens FK_OpenIddictTokens_OpenIddictAuthorizations_AuthorizationId; Type: FK CONSTRAINT; Schema: auth; Owner: -
--

ALTER TABLE ONLY auth."OpenIddictTokens"
    ADD CONSTRAINT "FK_OpenIddictTokens_OpenIddictAuthorizations_AuthorizationId" FOREIGN KEY ("AuthorizationId") REFERENCES auth."OpenIddictAuthorizations"("Id");


--
-- Name: MessageThreadParticipant FK_MessageThreadParticipant_MessageThread_MessageThreadId; Type: FK CONSTRAINT; Schema: communication; Owner: -
--

ALTER TABLE ONLY communication."MessageThreadParticipant"
    ADD CONSTRAINT "FK_MessageThreadParticipant_MessageThread_MessageThreadId" FOREIGN KEY ("MessageThreadId") REFERENCES communication."MessageThread"("Id") ON DELETE CASCADE;


--
-- Name: MessageThreadParticipant FK_MessageThreadParticipant_Person_PersonId; Type: FK CONSTRAINT; Schema: communication; Owner: -
--

ALTER TABLE ONLY communication."MessageThreadParticipant"
    ADD CONSTRAINT "FK_MessageThreadParticipant_Person_PersonId" FOREIGN KEY ("PersonId") REFERENCES person."Person"("Id") ON DELETE CASCADE;


--
-- Name: MessageThread FK_MessageThread_Ingredient_IngredientId; Type: FK CONSTRAINT; Schema: communication; Owner: -
--

ALTER TABLE ONLY communication."MessageThread"
    ADD CONSTRAINT "FK_MessageThread_Ingredient_IngredientId" FOREIGN KEY ("IngredientId") REFERENCES recipe."Ingredient"("Id") ON DELETE SET NULL;


--
-- Name: MessageThread FK_MessageThread_Plan_PlanId; Type: FK CONSTRAINT; Schema: communication; Owner: -
--

ALTER TABLE ONLY communication."MessageThread"
    ADD CONSTRAINT "FK_MessageThread_Plan_PlanId" FOREIGN KEY ("PlanId") REFERENCES plan."Plan"("Id") ON DELETE SET NULL;


--
-- Name: MessageThread FK_MessageThread_Recipe_RecipeId; Type: FK CONSTRAINT; Schema: communication; Owner: -
--

ALTER TABLE ONLY communication."MessageThread"
    ADD CONSTRAINT "FK_MessageThread_Recipe_RecipeId" FOREIGN KEY ("RecipeId") REFERENCES recipe."Recipe"("Id") ON DELETE SET NULL;


--
-- Name: Message FK_Message_MessageThread_MessageThreadId; Type: FK CONSTRAINT; Schema: communication; Owner: -
--

ALTER TABLE ONLY communication."Message"
    ADD CONSTRAINT "FK_Message_MessageThread_MessageThreadId" FOREIGN KEY ("MessageThreadId") REFERENCES communication."MessageThread"("Id") ON DELETE CASCADE;


--
-- Name: Message FK_Message_Person_SenderPersonId; Type: FK CONSTRAINT; Schema: communication; Owner: -
--

ALTER TABLE ONLY communication."Message"
    ADD CONSTRAINT "FK_Message_Person_SenderPersonId" FOREIGN KEY ("SenderPersonId") REFERENCES person."Person"("Id") ON DELETE CASCADE;


--
-- Name: CurationFeedback FK_CurationFeedback_Person_AdminId; Type: FK CONSTRAINT; Schema: curation; Owner: -
--

ALTER TABLE ONLY curation."CurationFeedback"
    ADD CONSTRAINT "FK_CurationFeedback_Person_AdminId" FOREIGN KEY ("AdminId") REFERENCES person."Person"("Id") ON DELETE RESTRICT;


--
-- Name: CurationFeedback FK_CurationFeedback_Reference_EntityTypeId; Type: FK CONSTRAINT; Schema: curation; Owner: -
--

ALTER TABLE ONLY curation."CurationFeedback"
    ADD CONSTRAINT "FK_CurationFeedback_Reference_EntityTypeId" FOREIGN KEY ("EntityTypeId") REFERENCES reference."Reference"("Id") ON DELETE RESTRICT;


--
-- Name: CurationFeedback FK_CurationFeedback_Reference_FeedbackTypeId; Type: FK CONSTRAINT; Schema: curation; Owner: -
--

ALTER TABLE ONLY curation."CurationFeedback"
    ADD CONSTRAINT "FK_CurationFeedback_Reference_FeedbackTypeId" FOREIGN KEY ("FeedbackTypeId") REFERENCES reference."Reference"("Id") ON DELETE RESTRICT;


--
-- Name: FoodCatalogProposal FK_FoodCatalogProposal_Ingredient_IngredientId; Type: FK CONSTRAINT; Schema: curation; Owner: -
--

ALTER TABLE ONLY curation."FoodCatalogProposal"
    ADD CONSTRAINT "FK_FoodCatalogProposal_Ingredient_IngredientId" FOREIGN KEY ("IngredientId") REFERENCES recipe."Ingredient"("Id") ON DELETE CASCADE;


--
-- Name: MeasurementCategory FK_MeasurementCategory_Measurement_BaseUnitId; Type: FK CONSTRAINT; Schema: measurement; Owner: -
--

ALTER TABLE ONLY measurement."MeasurementCategory"
    ADD CONSTRAINT "FK_MeasurementCategory_Measurement_BaseUnitId" FOREIGN KEY ("BaseUnitId") REFERENCES measurement."Measurement"("Id") ON DELETE RESTRICT;


--
-- Name: MeasurementConversion FK_MeasurementConversion_Measurement_FromMeasurementId; Type: FK CONSTRAINT; Schema: measurement; Owner: -
--

ALTER TABLE ONLY measurement."MeasurementConversion"
    ADD CONSTRAINT "FK_MeasurementConversion_Measurement_FromMeasurementId" FOREIGN KEY ("FromMeasurementId") REFERENCES measurement."Measurement"("Id") ON DELETE RESTRICT;


--
-- Name: MeasurementConversion FK_MeasurementConversion_Measurement_ToMeasurementId; Type: FK CONSTRAINT; Schema: measurement; Owner: -
--

ALTER TABLE ONLY measurement."MeasurementConversion"
    ADD CONSTRAINT "FK_MeasurementConversion_Measurement_ToMeasurementId" FOREIGN KEY ("ToMeasurementId") REFERENCES measurement."Measurement"("Id") ON DELETE RESTRICT;


--
-- Name: Measurement FK_Measurement_Ingredient_IngredientId; Type: FK CONSTRAINT; Schema: measurement; Owner: -
--

ALTER TABLE ONLY measurement."Measurement"
    ADD CONSTRAINT "FK_Measurement_Ingredient_IngredientId" FOREIGN KEY ("IngredientId") REFERENCES recipe."Ingredient"("Id") ON DELETE RESTRICT;


--
-- Name: Measurement FK_Measurement_MeasurementCategory_MeasurementCategoryId; Type: FK CONSTRAINT; Schema: measurement; Owner: -
--

ALTER TABLE ONLY measurement."Measurement"
    ADD CONSTRAINT "FK_Measurement_MeasurementCategory_MeasurementCategoryId" FOREIGN KEY ("MeasurementCategoryId") REFERENCES measurement."MeasurementCategory"("Id") ON DELETE RESTRICT;


--
-- Name: Measurement FK_Measurement_Measurement_DefaultMeasurementId; Type: FK CONSTRAINT; Schema: measurement; Owner: -
--

ALTER TABLE ONLY measurement."Measurement"
    ADD CONSTRAINT "FK_Measurement_Measurement_DefaultMeasurementId" FOREIGN KEY ("DefaultMeasurementId") REFERENCES measurement."Measurement"("Id") ON DELETE RESTRICT;


--
-- Name: Measurement FK_Measurement_Measurement_NutrientMeasurementEntity_DefaultMe~; Type: FK CONSTRAINT; Schema: measurement; Owner: -
--

ALTER TABLE ONLY measurement."Measurement"
    ADD CONSTRAINT "FK_Measurement_Measurement_NutrientMeasurementEntity_DefaultMe~" FOREIGN KEY ("NutrientMeasurementEntity_DefaultMeasurementId") REFERENCES measurement."Measurement"("Id") ON DELETE RESTRICT;


--
-- Name: Measurement FK_Measurement_Measurement_PreferredMeasurementId; Type: FK CONSTRAINT; Schema: measurement; Owner: -
--

ALTER TABLE ONLY measurement."Measurement"
    ADD CONSTRAINT "FK_Measurement_Measurement_PreferredMeasurementId" FOREIGN KEY ("PreferredMeasurementId") REFERENCES measurement."Measurement"("Id") ON DELETE RESTRICT;


--
-- Name: Measurement FK_Measurement_Measurement_StandardMeasurementId; Type: FK CONSTRAINT; Schema: measurement; Owner: -
--

ALTER TABLE ONLY measurement."Measurement"
    ADD CONSTRAINT "FK_Measurement_Measurement_StandardMeasurementId" FOREIGN KEY ("StandardMeasurementId") REFERENCES measurement."Measurement"("Id") ON DELETE RESTRICT;


--
-- Name: Measurement FK_Measurement_Nutrient_NutrientId; Type: FK CONSTRAINT; Schema: measurement; Owner: -
--

ALTER TABLE ONLY measurement."Measurement"
    ADD CONSTRAINT "FK_Measurement_Nutrient_NutrientId" FOREIGN KEY ("NutrientId") REFERENCES nutrient."Nutrient"("Id") ON DELETE RESTRICT;


--
-- Name: IngredientNutrient FK_IngredientNutrient_Ingredient_IngredientId; Type: FK CONSTRAINT; Schema: nutrient; Owner: -
--

ALTER TABLE ONLY nutrient."IngredientNutrient"
    ADD CONSTRAINT "FK_IngredientNutrient_Ingredient_IngredientId" FOREIGN KEY ("IngredientId") REFERENCES recipe."Ingredient"("Id") ON DELETE RESTRICT;


--
-- Name: IngredientNutrient FK_IngredientNutrient_Measurement_MeasurementId; Type: FK CONSTRAINT; Schema: nutrient; Owner: -
--

ALTER TABLE ONLY nutrient."IngredientNutrient"
    ADD CONSTRAINT "FK_IngredientNutrient_Measurement_MeasurementId" FOREIGN KEY ("MeasurementId") REFERENCES measurement."Measurement"("Id") ON DELETE RESTRICT;


--
-- Name: IngredientNutrient FK_IngredientNutrient_Nutrient_NutrientId; Type: FK CONSTRAINT; Schema: nutrient; Owner: -
--

ALTER TABLE ONLY nutrient."IngredientNutrient"
    ADD CONSTRAINT "FK_IngredientNutrient_Nutrient_NutrientId" FOREIGN KEY ("NutrientId") REFERENCES nutrient."Nutrient"("Id") ON DELETE RESTRICT;


--
-- Name: NutrientGuideline FK_NutrientGuideline_Measurement_MeasurementId; Type: FK CONSTRAINT; Schema: nutrient; Owner: -
--

ALTER TABLE ONLY nutrient."NutrientGuideline"
    ADD CONSTRAINT "FK_NutrientGuideline_Measurement_MeasurementId" FOREIGN KEY ("MeasurementId") REFERENCES measurement."Measurement"("Id") ON DELETE RESTRICT;


--
-- Name: NutrientGuideline FK_NutrientGuideline_Nutrient_NutrientId; Type: FK CONSTRAINT; Schema: nutrient; Owner: -
--

ALTER TABLE ONLY nutrient."NutrientGuideline"
    ADD CONSTRAINT "FK_NutrientGuideline_Nutrient_NutrientId" FOREIGN KEY ("NutrientId") REFERENCES nutrient."Nutrient"("Id") ON DELETE RESTRICT;


--
-- Name: NutrientGuideline FK_NutrientGuideline_Reference_GoalTypeId; Type: FK CONSTRAINT; Schema: nutrient; Owner: -
--

ALTER TABLE ONLY nutrient."NutrientGuideline"
    ADD CONSTRAINT "FK_NutrientGuideline_Reference_GoalTypeId" FOREIGN KEY ("GoalTypeId") REFERENCES reference."Reference"("Id") ON DELETE RESTRICT;


--
-- Name: Nutrient FK_Nutrient_Measurement_DefaultMeasurementId; Type: FK CONSTRAINT; Schema: nutrient; Owner: -
--

ALTER TABLE ONLY nutrient."Nutrient"
    ADD CONSTRAINT "FK_Nutrient_Measurement_DefaultMeasurementId" FOREIGN KEY ("DefaultMeasurementId") REFERENCES measurement."Measurement"("Id") ON DELETE RESTRICT;


--
-- Name: Nutrient FK_Nutrient_Nutrient_ParentNutrientId; Type: FK CONSTRAINT; Schema: nutrient; Owner: -
--

ALTER TABLE ONLY nutrient."Nutrient"
    ADD CONSTRAINT "FK_Nutrient_Nutrient_ParentNutrientId" FOREIGN KEY ("ParentNutrientId") REFERENCES nutrient."Nutrient"("Id") ON DELETE RESTRICT;


--
-- Name: Invitation FK_Invitation_Person_InviteePersonId; Type: FK CONSTRAINT; Schema: person; Owner: -
--

ALTER TABLE ONLY person."Invitation"
    ADD CONSTRAINT "FK_Invitation_Person_InviteePersonId" FOREIGN KEY ("InviteePersonId") REFERENCES person."Person"("Id") ON DELETE RESTRICT;


--
-- Name: Invitation FK_Invitation_Person_InviterPersonId; Type: FK CONSTRAINT; Schema: person; Owner: -
--

ALTER TABLE ONLY person."Invitation"
    ADD CONSTRAINT "FK_Invitation_Person_InviterPersonId" FOREIGN KEY ("InviterPersonId") REFERENCES person."Person"("Id") ON DELETE RESTRICT;


--
-- Name: Invitation FK_Invitation_Plan_PlanId; Type: FK CONSTRAINT; Schema: person; Owner: -
--

ALTER TABLE ONLY person."Invitation"
    ADD CONSTRAINT "FK_Invitation_Plan_PlanId" FOREIGN KEY ("PlanId") REFERENCES plan."Plan"("Id") ON DELETE RESTRICT;


--
-- Name: PersonAttribute FK_PersonAttribute_Person_PersonId; Type: FK CONSTRAINT; Schema: person; Owner: -
--

ALTER TABLE ONLY person."PersonAttribute"
    ADD CONSTRAINT "FK_PersonAttribute_Person_PersonId" FOREIGN KEY ("PersonId") REFERENCES person."Person"("Id") ON DELETE CASCADE;


--
-- Name: PersonAttribute FK_PersonAttribute_Reference_AttributeTypeId; Type: FK CONSTRAINT; Schema: person; Owner: -
--

ALTER TABLE ONLY person."PersonAttribute"
    ADD CONSTRAINT "FK_PersonAttribute_Reference_AttributeTypeId" FOREIGN KEY ("AttributeTypeId") REFERENCES reference."Reference"("Id") ON DELETE CASCADE;


--
-- Name: EnrollmentEvent FK_EnrollmentEvent_HouseholdInviteToken_InviteTokenId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."EnrollmentEvent"
    ADD CONSTRAINT "FK_EnrollmentEvent_HouseholdInviteToken_InviteTokenId" FOREIGN KEY ("InviteTokenId") REFERENCES plan."HouseholdInviteToken"("Id") ON DELETE SET NULL;


--
-- Name: EnrollmentEvent FK_EnrollmentEvent_Household_HouseholdId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."EnrollmentEvent"
    ADD CONSTRAINT "FK_EnrollmentEvent_Household_HouseholdId" FOREIGN KEY ("HouseholdId") REFERENCES plan."Household"("Id") ON DELETE CASCADE;


--
-- Name: EnrollmentEvent FK_EnrollmentEvent_Person_PersonId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."EnrollmentEvent"
    ADD CONSTRAINT "FK_EnrollmentEvent_Person_PersonId" FOREIGN KEY ("PersonId") REFERENCES person."Person"("Id") ON DELETE CASCADE;


--
-- Name: FoodGroupRule FK_FoodGroupRule_Household_HouseholdId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."FoodGroupRule"
    ADD CONSTRAINT "FK_FoodGroupRule_Household_HouseholdId" FOREIGN KEY ("HouseholdId") REFERENCES plan."Household"("Id") ON DELETE CASCADE;


--
-- Name: FoodGroupRule FK_FoodGroupRule_Reference_FoodGroupId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."FoodGroupRule"
    ADD CONSTRAINT "FK_FoodGroupRule_Reference_FoodGroupId" FOREIGN KEY ("FoodGroupId") REFERENCES reference."Reference"("Id") ON DELETE RESTRICT;


--
-- Name: FoodGroupRule FK_FoodGroupRule_Reference_MealTypeId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."FoodGroupRule"
    ADD CONSTRAINT "FK_FoodGroupRule_Reference_MealTypeId" FOREIGN KEY ("MealTypeId") REFERENCES reference."Reference"("Id") ON DELETE RESTRICT;


--
-- Name: GoalItem FK_GoalItem_Goal_GoalId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."GoalItem"
    ADD CONSTRAINT "FK_GoalItem_Goal_GoalId" FOREIGN KEY ("GoalId") REFERENCES plan."Goal"("Id") ON DELETE CASCADE;


--
-- Name: GoalItem FK_GoalItem_Ingredient_IngredientId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."GoalItem"
    ADD CONSTRAINT "FK_GoalItem_Ingredient_IngredientId" FOREIGN KEY ("IngredientId") REFERENCES recipe."Ingredient"("Id") ON DELETE RESTRICT;


--
-- Name: GoalItem FK_GoalItem_Measurement_MeasurementId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."GoalItem"
    ADD CONSTRAINT "FK_GoalItem_Measurement_MeasurementId" FOREIGN KEY ("MeasurementId") REFERENCES measurement."Measurement"("Id") ON DELETE RESTRICT;


--
-- Name: GoalItem FK_GoalItem_Nutrient_NutrientId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."GoalItem"
    ADD CONSTRAINT "FK_GoalItem_Nutrient_NutrientId" FOREIGN KEY ("NutrientId") REFERENCES nutrient."Nutrient"("Id") ON DELETE RESTRICT;


--
-- Name: GoalItem FK_GoalItem_Reference_TimeframeTypeId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."GoalItem"
    ADD CONSTRAINT "FK_GoalItem_Reference_TimeframeTypeId" FOREIGN KEY ("TimeframeTypeId") REFERENCES reference."Reference"("Id") ON DELETE RESTRICT;


--
-- Name: Goal FK_Goal_Plan_PlanId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."Goal"
    ADD CONSTRAINT "FK_Goal_Plan_PlanId" FOREIGN KEY ("PlanId") REFERENCES plan."Plan"("Id") ON DELETE CASCADE;


--
-- Name: Goal FK_Goal_Reference_GoalTypeId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."Goal"
    ADD CONSTRAINT "FK_Goal_Reference_GoalTypeId" FOREIGN KEY ("GoalTypeId") REFERENCES reference."Reference"("Id") ON DELETE RESTRICT;


--
-- Name: HouseholdCookbookRecipe FK_HouseholdCookbookRecipe_HouseholdCookbook_HouseholdCookbook~; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."HouseholdCookbookRecipe"
    ADD CONSTRAINT "FK_HouseholdCookbookRecipe_HouseholdCookbook_HouseholdCookbook~" FOREIGN KEY ("HouseholdCookbookId") REFERENCES plan."HouseholdCookbook"("Id") ON DELETE CASCADE;


--
-- Name: HouseholdCookbookRecipe FK_HouseholdCookbookRecipe_Recipe_RecipeId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."HouseholdCookbookRecipe"
    ADD CONSTRAINT "FK_HouseholdCookbookRecipe_Recipe_RecipeId" FOREIGN KEY ("RecipeId") REFERENCES recipe."Recipe"("Id") ON DELETE RESTRICT;


--
-- Name: HouseholdCookbook FK_HouseholdCookbook_Household_HouseholdId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."HouseholdCookbook"
    ADD CONSTRAINT "FK_HouseholdCookbook_Household_HouseholdId" FOREIGN KEY ("HouseholdId") REFERENCES plan."Household"("Id") ON DELETE CASCADE;


--
-- Name: HouseholdEntityPlanEntity FK_HouseholdEntityPlanEntity_Household_HouseholdEntityId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."HouseholdEntityPlanEntity"
    ADD CONSTRAINT "FK_HouseholdEntityPlanEntity_Household_HouseholdEntityId" FOREIGN KEY ("HouseholdEntityId") REFERENCES plan."Household"("Id") ON DELETE CASCADE;


--
-- Name: HouseholdEntityPlanEntity FK_HouseholdEntityPlanEntity_Plan_PlansId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."HouseholdEntityPlanEntity"
    ADD CONSTRAINT "FK_HouseholdEntityPlanEntity_Plan_PlansId" FOREIGN KEY ("PlansId") REFERENCES plan."Plan"("Id") ON DELETE CASCADE;


--
-- Name: HouseholdEventNotifier FK_HouseholdEventNotifier_Household_HouseholdId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."HouseholdEventNotifier"
    ADD CONSTRAINT "FK_HouseholdEventNotifier_Household_HouseholdId" FOREIGN KEY ("HouseholdId") REFERENCES plan."Household"("Id") ON DELETE CASCADE;


--
-- Name: HouseholdIngredient FK_HouseholdIngredient_Household_HouseholdId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."HouseholdIngredient"
    ADD CONSTRAINT "FK_HouseholdIngredient_Household_HouseholdId" FOREIGN KEY ("HouseholdId") REFERENCES plan."Household"("Id") ON DELETE CASCADE;


--
-- Name: HouseholdIngredient FK_HouseholdIngredient_Ingredient_IngredientId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."HouseholdIngredient"
    ADD CONSTRAINT "FK_HouseholdIngredient_Ingredient_IngredientId" FOREIGN KEY ("IngredientId") REFERENCES recipe."Ingredient"("Id") ON DELETE RESTRICT;


--
-- Name: HouseholdInviteToken FK_HouseholdInviteToken_Household_HouseholdId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."HouseholdInviteToken"
    ADD CONSTRAINT "FK_HouseholdInviteToken_Household_HouseholdId" FOREIGN KEY ("HouseholdId") REFERENCES plan."Household"("Id") ON DELETE CASCADE;


--
-- Name: HouseholdMember FK_HouseholdMember_Household_HouseholdId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."HouseholdMember"
    ADD CONSTRAINT "FK_HouseholdMember_Household_HouseholdId" FOREIGN KEY ("HouseholdId") REFERENCES plan."Household"("Id") ON DELETE CASCADE;


--
-- Name: HouseholdMember FK_HouseholdMember_Person_PersonId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."HouseholdMember"
    ADD CONSTRAINT "FK_HouseholdMember_Person_PersonId" FOREIGN KEY ("PersonId") REFERENCES person."Person"("Id") ON DELETE CASCADE;


--
-- Name: HouseholdPreference FK_HouseholdPreference_Household_HouseholdId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."HouseholdPreference"
    ADD CONSTRAINT "FK_HouseholdPreference_Household_HouseholdId" FOREIGN KEY ("HouseholdId") REFERENCES plan."Household"("Id") ON DELETE CASCADE;


--
-- Name: HouseholdRecipeAction FK_HouseholdRecipeAction_Household_HouseholdId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."HouseholdRecipeAction"
    ADD CONSTRAINT "FK_HouseholdRecipeAction_Household_HouseholdId" FOREIGN KEY ("HouseholdId") REFERENCES plan."Household"("Id") ON DELETE CASCADE;


--
-- Name: HouseholdRecipeAction FK_HouseholdRecipeAction_Person_ActorId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."HouseholdRecipeAction"
    ADD CONSTRAINT "FK_HouseholdRecipeAction_Person_ActorId" FOREIGN KEY ("ActorId") REFERENCES person."Person"("Id") ON DELETE RESTRICT;


--
-- Name: HouseholdRecipeAction FK_HouseholdRecipeAction_Recipe_RecipeId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."HouseholdRecipeAction"
    ADD CONSTRAINT "FK_HouseholdRecipeAction_Recipe_RecipeId" FOREIGN KEY ("RecipeId") REFERENCES recipe."Recipe"("Id") ON DELETE RESTRICT;


--
-- Name: HouseholdRecipe FK_HouseholdRecipe_Household_HouseholdId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."HouseholdRecipe"
    ADD CONSTRAINT "FK_HouseholdRecipe_Household_HouseholdId" FOREIGN KEY ("HouseholdId") REFERENCES plan."Household"("Id") ON DELETE CASCADE;


--
-- Name: HouseholdRecipe FK_HouseholdRecipe_Recipe_RecipeId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."HouseholdRecipe"
    ADD CONSTRAINT "FK_HouseholdRecipe_Recipe_RecipeId" FOREIGN KEY ("RecipeId") REFERENCES recipe."Recipe"("Id") ON DELETE RESTRICT;


--
-- Name: HouseholdTool FK_HouseholdTool_Household_HouseholdId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."HouseholdTool"
    ADD CONSTRAINT "FK_HouseholdTool_Household_HouseholdId" FOREIGN KEY ("HouseholdId") REFERENCES plan."Household"("Id") ON DELETE CASCADE;


--
-- Name: HouseholdTool FK_HouseholdTool_Reference_ToolId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."HouseholdTool"
    ADD CONSTRAINT "FK_HouseholdTool_Reference_ToolId" FOREIGN KEY ("ToolId") REFERENCES reference."Reference"("Id") ON DELETE RESTRICT;


--
-- Name: HouseholdWebhook FK_HouseholdWebhook_Household_HouseholdId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."HouseholdWebhook"
    ADD CONSTRAINT "FK_HouseholdWebhook_Household_HouseholdId" FOREIGN KEY ("HouseholdId") REFERENCES plan."Household"("Id") ON DELETE CASCADE;


--
-- Name: Household FK_Household_HouseholdGroup_HouseholdGroupId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."Household"
    ADD CONSTRAINT "FK_Household_HouseholdGroup_HouseholdGroupId" FOREIGN KEY ("HouseholdGroupId") REFERENCES plan."HouseholdGroup"("Id") ON DELETE RESTRICT;


--
-- Name: MacroGoal FK_MacroGoal_Household_HouseholdId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."MacroGoal"
    ADD CONSTRAINT "FK_MacroGoal_Household_HouseholdId" FOREIGN KEY ("HouseholdId") REFERENCES plan."Household"("Id") ON DELETE CASCADE;


--
-- Name: MacroGoal FK_MacroGoal_Person_PersonId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."MacroGoal"
    ADD CONSTRAINT "FK_MacroGoal_Person_PersonId" FOREIGN KEY ("PersonId") REFERENCES person."Person"("Id") ON DELETE CASCADE;


--
-- Name: MealPlanExclusion FK_MealPlanExclusion_Household_HouseholdId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."MealPlanExclusion"
    ADD CONSTRAINT "FK_MealPlanExclusion_Household_HouseholdId" FOREIGN KEY ("HouseholdId") REFERENCES plan."Household"("Id") ON DELETE CASCADE;


--
-- Name: MealPlanExclusion FK_MealPlanExclusion_Person_PersonId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."MealPlanExclusion"
    ADD CONSTRAINT "FK_MealPlanExclusion_Person_PersonId" FOREIGN KEY ("PersonId") REFERENCES person."Person"("Id") ON DELETE CASCADE;


--
-- Name: MealPlanExclusion FK_MealPlanExclusion_Reference_MealTypeId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."MealPlanExclusion"
    ADD CONSTRAINT "FK_MealPlanExclusion_Reference_MealTypeId" FOREIGN KEY ("MealTypeId") REFERENCES reference."Reference"("Id") ON DELETE RESTRICT;


--
-- Name: MealPlanRule FK_MealPlanRule_Household_HouseholdId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."MealPlanRule"
    ADD CONSTRAINT "FK_MealPlanRule_Household_HouseholdId" FOREIGN KEY ("HouseholdId") REFERENCES plan."Household"("Id") ON DELETE CASCADE;


--
-- Name: MealPlanRule FK_MealPlanRule_Reference_DayOfWeekId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."MealPlanRule"
    ADD CONSTRAINT "FK_MealPlanRule_Reference_DayOfWeekId" FOREIGN KEY ("DayOfWeekId") REFERENCES reference."Reference"("Id") ON DELETE RESTRICT;


--
-- Name: MealPlanRule FK_MealPlanRule_Reference_MealTypeId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."MealPlanRule"
    ADD CONSTRAINT "FK_MealPlanRule_Reference_MealTypeId" FOREIGN KEY ("MealTypeId") REFERENCES reference."Reference"("Id") ON DELETE RESTRICT;


--
-- Name: MealPlan FK_MealPlan_Household_HouseholdId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."MealPlan"
    ADD CONSTRAINT "FK_MealPlan_Household_HouseholdId" FOREIGN KEY ("HouseholdId") REFERENCES plan."Household"("Id") ON DELETE CASCADE;


--
-- Name: MealPlan FK_MealPlan_Ingredient_IngredientId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."MealPlan"
    ADD CONSTRAINT "FK_MealPlan_Ingredient_IngredientId" FOREIGN KEY ("IngredientId") REFERENCES recipe."Ingredient"("Id") ON DELETE RESTRICT;


--
-- Name: MealPlan FK_MealPlan_Measurement_MeasurementId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."MealPlan"
    ADD CONSTRAINT "FK_MealPlan_Measurement_MeasurementId" FOREIGN KEY ("MeasurementId") REFERENCES measurement."Measurement"("Id") ON DELETE RESTRICT;


--
-- Name: MealPlan FK_MealPlan_Person_AuthorId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."MealPlan"
    ADD CONSTRAINT "FK_MealPlan_Person_AuthorId" FOREIGN KEY ("AuthorId") REFERENCES person."Person"("Id") ON DELETE RESTRICT;


--
-- Name: MealPlan FK_MealPlan_Recipe_RecipeId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."MealPlan"
    ADD CONSTRAINT "FK_MealPlan_Recipe_RecipeId" FOREIGN KEY ("RecipeId") REFERENCES recipe."Recipe"("Id") ON DELETE RESTRICT;


--
-- Name: MealPlan FK_MealPlan_Reference_MealTypeId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."MealPlan"
    ADD CONSTRAINT "FK_MealPlan_Reference_MealTypeId" FOREIGN KEY ("MealTypeId") REFERENCES reference."Reference"("Id") ON DELETE RESTRICT;


--
-- Name: meal_recipe_index FK_MealRecipeIndex_MealEntity_MealId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan.meal_recipe_index
    ADD CONSTRAINT "FK_MealRecipeIndex_MealEntity_MealId" FOREIGN KEY ("MealId") REFERENCES plan."Meal"("Id") ON DELETE CASCADE;


--
-- Name: meal_recipe_index FK_MealRecipeIndex_RecipeEntity_RecipeId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan.meal_recipe_index
    ADD CONSTRAINT "FK_MealRecipeIndex_RecipeEntity_RecipeId" FOREIGN KEY ("RecipeId") REFERENCES recipe."Recipe"("Id") ON DELETE CASCADE;


--
-- Name: Meal FK_Meal_Plan_PlanId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."Meal"
    ADD CONSTRAINT "FK_Meal_Plan_PlanId" FOREIGN KEY ("PlanId") REFERENCES plan."Plan"("Id") ON DELETE CASCADE;


--
-- Name: Meal FK_Meal_Reference_MealTypeId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."Meal"
    ADD CONSTRAINT "FK_Meal_Reference_MealTypeId" FOREIGN KEY ("MealTypeId") REFERENCES reference."Reference"("Id") ON DELETE RESTRICT;


--
-- Name: MemberPolicy FK_MemberPolicy_Household_HouseholdId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."MemberPolicy"
    ADD CONSTRAINT "FK_MemberPolicy_Household_HouseholdId" FOREIGN KEY ("HouseholdId") REFERENCES plan."Household"("Id") ON DELETE CASCADE;


--
-- Name: MemberPolicy FK_MemberPolicy_Person_PersonId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."MemberPolicy"
    ADD CONSTRAINT "FK_MemberPolicy_Person_PersonId" FOREIGN KEY ("PersonId") REFERENCES person."Person"("Id") ON DELETE CASCADE;


--
-- Name: PlanParticipant FK_PlanParticipant_Person_PersonId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."PlanParticipant"
    ADD CONSTRAINT "FK_PlanParticipant_Person_PersonId" FOREIGN KEY ("PersonId") REFERENCES person."Person"("Id") ON DELETE CASCADE;


--
-- Name: PlanParticipant FK_PlanParticipant_Plan_PlanId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."PlanParticipant"
    ADD CONSTRAINT "FK_PlanParticipant_Plan_PlanId" FOREIGN KEY ("PlanId") REFERENCES plan."Plan"("Id") ON DELETE CASCADE;


--
-- Name: PlanParticipant FK_PlanParticipant_Reference_RoleRefId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."PlanParticipant"
    ADD CONSTRAINT "FK_PlanParticipant_Reference_RoleRefId" FOREIGN KEY ("RoleRefId") REFERENCES reference."Reference"("Id") ON DELETE RESTRICT;


--
-- Name: Plan FK_Plan_Person_AuthorId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."Plan"
    ADD CONSTRAINT "FK_Plan_Person_AuthorId" FOREIGN KEY ("AuthorId") REFERENCES person."Person"("Id") ON DELETE RESTRICT;


--
-- Name: Plan FK_Plan_Plan_ParentPlanId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."Plan"
    ADD CONSTRAINT "FK_Plan_Plan_ParentPlanId" FOREIGN KEY ("ParentPlanId") REFERENCES plan."Plan"("Id") ON DELETE RESTRICT;


--
-- Name: Plan FK_Plan_Reference_CurationStatusId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."Plan"
    ADD CONSTRAINT "FK_Plan_Reference_CurationStatusId" FOREIGN KEY ("CurationStatusId") REFERENCES reference."Reference"("Id") ON DELETE RESTRICT;


--
-- Name: RestrictionCriterion FK_RestrictionCriterion_Ingredient_IngredientId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."RestrictionCriterion"
    ADD CONSTRAINT "FK_RestrictionCriterion_Ingredient_IngredientId" FOREIGN KEY ("IngredientId") REFERENCES recipe."Ingredient"("Id") ON DELETE CASCADE;


--
-- Name: RestrictionCriterion FK_RestrictionCriterion_Nutrient_NutrientId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."RestrictionCriterion"
    ADD CONSTRAINT "FK_RestrictionCriterion_Nutrient_NutrientId" FOREIGN KEY ("NutrientId") REFERENCES nutrient."Nutrient"("Id") ON DELETE CASCADE;


--
-- Name: RestrictionCriterion FK_RestrictionCriterion_Reference_RestrictionTypeId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."RestrictionCriterion"
    ADD CONSTRAINT "FK_RestrictionCriterion_Reference_RestrictionTypeId" FOREIGN KEY ("RestrictionTypeId") REFERENCES reference."Reference"("Id") ON DELETE CASCADE;


--
-- Name: Restriction FK_Restriction_Ingredient_IngredientId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."Restriction"
    ADD CONSTRAINT "FK_Restriction_Ingredient_IngredientId" FOREIGN KEY ("IngredientId") REFERENCES recipe."Ingredient"("Id") ON DELETE RESTRICT;


--
-- Name: Restriction FK_Restriction_Nutrient_NutrientId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."Restriction"
    ADD CONSTRAINT "FK_Restriction_Nutrient_NutrientId" FOREIGN KEY ("NutrientId") REFERENCES nutrient."Nutrient"("Id") ON DELETE RESTRICT;


--
-- Name: Restriction FK_Restriction_Person_PersonEntityId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."Restriction"
    ADD CONSTRAINT "FK_Restriction_Person_PersonEntityId" FOREIGN KEY ("PersonEntityId") REFERENCES person."Person"("Id");


--
-- Name: Restriction FK_Restriction_Person_PersonId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."Restriction"
    ADD CONSTRAINT "FK_Restriction_Person_PersonId" FOREIGN KEY ("PersonId") REFERENCES person."Person"("Id") ON DELETE CASCADE;


--
-- Name: Restriction FK_Restriction_Plan_PlanId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."Restriction"
    ADD CONSTRAINT "FK_Restriction_Plan_PlanId" FOREIGN KEY ("PlanId") REFERENCES plan."Plan"("Id") ON DELETE CASCADE;


--
-- Name: Restriction FK_Restriction_Reference_RestrictionTypeId; Type: FK CONSTRAINT; Schema: plan; Owner: -
--

ALTER TABLE ONLY plan."Restriction"
    ADD CONSTRAINT "FK_Restriction_Reference_RestrictionTypeId" FOREIGN KEY ("RestrictionTypeId") REFERENCES reference."Reference"("Id") ON DELETE RESTRICT;


--
-- Name: DataProcessingLog FK_DataProcessingLog_Person_PersonId; Type: FK CONSTRAINT; Schema: privacy; Owner: -
--

ALTER TABLE ONLY privacy."DataProcessingLog"
    ADD CONSTRAINT "FK_DataProcessingLog_Person_PersonId" FOREIGN KEY ("PersonId") REFERENCES person."Person"("Id") ON DELETE CASCADE;


--
-- Name: PrivacyRequest FK_PrivacyRequest_Person_PersonId; Type: FK CONSTRAINT; Schema: privacy; Owner: -
--

ALTER TABLE ONLY privacy."PrivacyRequest"
    ADD CONSTRAINT "FK_PrivacyRequest_Person_PersonId" FOREIGN KEY ("PersonId") REFERENCES person."Person"("Id") ON DELETE CASCADE;


--
-- Name: UserConsent FK_UserConsent_Person_PersonId; Type: FK CONSTRAINT; Schema: privacy; Owner: -
--

ALTER TABLE ONLY privacy."UserConsent"
    ADD CONSTRAINT "FK_UserConsent_Person_PersonId" FOREIGN KEY ("PersonId") REFERENCES person."Person"("Id") ON DELETE CASCADE;


--
-- Name: AudienceMember FK_AudienceMember_Audience_AudienceId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."AudienceMember"
    ADD CONSTRAINT "FK_AudienceMember_Audience_AudienceId" FOREIGN KEY ("AudienceId") REFERENCES recipe."Audience"("Id") ON DELETE CASCADE;


--
-- Name: AudienceMember FK_AudienceMember_Household_HouseholdId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."AudienceMember"
    ADD CONSTRAINT "FK_AudienceMember_Household_HouseholdId" FOREIGN KEY ("HouseholdId") REFERENCES plan."Household"("Id") ON DELETE CASCADE;


--
-- Name: Audience FK_Audience_Person_OwnerPersonId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."Audience"
    ADD CONSTRAINT "FK_Audience_Person_OwnerPersonId" FOREIGN KEY ("OwnerPersonId") REFERENCES person."Person"("Id") ON DELETE CASCADE;


--
-- Name: IngredientAlias FK_IngredientAlias_Ingredient_IngredientId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."IngredientAlias"
    ADD CONSTRAINT "FK_IngredientAlias_Ingredient_IngredientId" FOREIGN KEY ("IngredientId") REFERENCES recipe."Ingredient"("Id") ON DELETE CASCADE;


--
-- Name: IngredientComponent FK_IngredientComponent_Ingredient_ComponentIngredientId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."IngredientComponent"
    ADD CONSTRAINT "FK_IngredientComponent_Ingredient_ComponentIngredientId" FOREIGN KEY ("ComponentIngredientId") REFERENCES recipe."Ingredient"("Id") ON DELETE RESTRICT;


--
-- Name: IngredientComponent FK_IngredientComponent_Ingredient_IngredientId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."IngredientComponent"
    ADD CONSTRAINT "FK_IngredientComponent_Ingredient_IngredientId" FOREIGN KEY ("IngredientId") REFERENCES recipe."Ingredient"("Id") ON DELETE CASCADE;


--
-- Name: IngredientContents FK_IngredientContents_Household_HouseholdId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."IngredientContents"
    ADD CONSTRAINT "FK_IngredientContents_Household_HouseholdId" FOREIGN KEY ("HouseholdId") REFERENCES plan."Household"("Id") ON DELETE CASCADE;


--
-- Name: IngredientContents FK_IngredientContents_Ingredient_IngredientId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."IngredientContents"
    ADD CONSTRAINT "FK_IngredientContents_Ingredient_IngredientId" FOREIGN KEY ("IngredientId") REFERENCES recipe."Ingredient"("Id") ON DELETE CASCADE;


--
-- Name: IngredientDietFreeze FK_IngredientDietFreeze_Ingredient_IngredientId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."IngredientDietFreeze"
    ADD CONSTRAINT "FK_IngredientDietFreeze_Ingredient_IngredientId" FOREIGN KEY ("IngredientId") REFERENCES recipe."Ingredient"("Id") ON DELETE CASCADE;


--
-- Name: IngredientExtras FK_IngredientExtras_Ingredient_IngredientId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."IngredientExtras"
    ADD CONSTRAINT "FK_IngredientExtras_Ingredient_IngredientId" FOREIGN KEY ("IngredientId") REFERENCES recipe."Ingredient"("Id") ON DELETE CASCADE;


--
-- Name: IngredientSubstitution FK_IngredientSubstitution_Ingredient_IngredientId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."IngredientSubstitution"
    ADD CONSTRAINT "FK_IngredientSubstitution_Ingredient_IngredientId" FOREIGN KEY ("IngredientId") REFERENCES recipe."Ingredient"("Id") ON DELETE CASCADE;


--
-- Name: IngredientSubstitution FK_IngredientSubstitution_Ingredient_SubstituteIngredientId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."IngredientSubstitution"
    ADD CONSTRAINT "FK_IngredientSubstitution_Ingredient_SubstituteIngredientId" FOREIGN KEY ("SubstituteIngredientId") REFERENCES recipe."Ingredient"("Id") ON DELETE RESTRICT;


--
-- Name: IngredientVerification FK_IngredientVerification_Household_HouseholdId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."IngredientVerification"
    ADD CONSTRAINT "FK_IngredientVerification_Household_HouseholdId" FOREIGN KEY ("HouseholdId") REFERENCES plan."Household"("Id") ON DELETE CASCADE;


--
-- Name: IngredientVerification FK_IngredientVerification_Ingredient_IngredientId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."IngredientVerification"
    ADD CONSTRAINT "FK_IngredientVerification_Ingredient_IngredientId" FOREIGN KEY ("IngredientId") REFERENCES recipe."Ingredient"("Id") ON DELETE CASCADE;


--
-- Name: IngredientWording FK_IngredientWording_Ingredient_IngredientId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."IngredientWording"
    ADD CONSTRAINT "FK_IngredientWording_Ingredient_IngredientId" FOREIGN KEY ("IngredientId") REFERENCES recipe."Ingredient"("Id") ON DELETE RESTRICT;


--
-- Name: Ingredient FK_Ingredient_Person_AuthorId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."Ingredient"
    ADD CONSTRAINT "FK_Ingredient_Person_AuthorId" FOREIGN KEY ("AuthorId") REFERENCES person."Person"("Id") ON DELETE RESTRICT;


--
-- Name: Ingredient FK_Ingredient_Reference_CurationStatusId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."Ingredient"
    ADD CONSTRAINT "FK_Ingredient_Reference_CurationStatusId" FOREIGN KEY ("CurationStatusId") REFERENCES reference."Reference"("Id") ON DELETE RESTRICT;


--
-- Name: Ingredient FK_Ingredient_Reference_FoodGroupId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."Ingredient"
    ADD CONSTRAINT "FK_Ingredient_Reference_FoodGroupId" FOREIGN KEY ("FoodGroupId") REFERENCES reference."Reference"("Id") ON DELETE RESTRICT;


--
-- Name: Ingredient FK_Ingredient_Reference_LabelId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."Ingredient"
    ADD CONSTRAINT "FK_Ingredient_Reference_LabelId" FOREIGN KEY ("LabelId") REFERENCES reference."Reference"("Id") ON DELETE RESTRICT;


--
-- Name: KitchenToolSuggestionRecipe FK_KitchenToolSuggestionRecipe_KitchenToolSuggestion_Suggestio~; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."KitchenToolSuggestionRecipe"
    ADD CONSTRAINT "FK_KitchenToolSuggestionRecipe_KitchenToolSuggestion_Suggestio~" FOREIGN KEY ("SuggestionId") REFERENCES recipe."KitchenToolSuggestion"("Id") ON DELETE CASCADE;


--
-- Name: KitchenToolSuggestionRecipe FK_KitchenToolSuggestionRecipe_Recipe_RecipeId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."KitchenToolSuggestionRecipe"
    ADD CONSTRAINT "FK_KitchenToolSuggestionRecipe_Recipe_RecipeId" FOREIGN KEY ("RecipeId") REFERENCES recipe."Recipe"("Id") ON DELETE CASCADE;


--
-- Name: KitchenToolSuggestion FK_KitchenToolSuggestion_KitchenToolSuggestion_MergedIntoId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."KitchenToolSuggestion"
    ADD CONSTRAINT "FK_KitchenToolSuggestion_KitchenToolSuggestion_MergedIntoId" FOREIGN KEY ("MergedIntoId") REFERENCES recipe."KitchenToolSuggestion"("Id") ON DELETE SET NULL;


--
-- Name: KitchenToolSuggestion FK_KitchenToolSuggestion_Reference_ToolId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."KitchenToolSuggestion"
    ADD CONSTRAINT "FK_KitchenToolSuggestion_Reference_ToolId" FOREIGN KEY ("ToolId") REFERENCES reference."Reference"("Id") ON DELETE SET NULL;


--
-- Name: RecipeAsset FK_RecipeAsset_Recipe_RecipeId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeAsset"
    ADD CONSTRAINT "FK_RecipeAsset_Recipe_RecipeId" FOREIGN KEY ("RecipeId") REFERENCES recipe."Recipe"("Id") ON DELETE CASCADE;


--
-- Name: RecipeAudience FK_RecipeAudience_Audience_AudienceId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeAudience"
    ADD CONSTRAINT "FK_RecipeAudience_Audience_AudienceId" FOREIGN KEY ("AudienceId") REFERENCES recipe."Audience"("Id") ON DELETE CASCADE;


--
-- Name: RecipeAudience FK_RecipeAudience_Recipe_RecipeId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeAudience"
    ADD CONSTRAINT "FK_RecipeAudience_Recipe_RecipeId" FOREIGN KEY ("RecipeId") REFERENCES recipe."Recipe"("Id") ON DELETE CASCADE;


--
-- Name: RecipeAugmentation FK_RecipeAugmentation_Ingredient_IngredientId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeAugmentation"
    ADD CONSTRAINT "FK_RecipeAugmentation_Ingredient_IngredientId" FOREIGN KEY ("IngredientId") REFERENCES recipe."Ingredient"("Id") ON DELETE RESTRICT;


--
-- Name: RecipeAugmentation FK_RecipeAugmentation_Measurement_MeasurementId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeAugmentation"
    ADD CONSTRAINT "FK_RecipeAugmentation_Measurement_MeasurementId" FOREIGN KEY ("MeasurementId") REFERENCES measurement."Measurement"("Id") ON DELETE RESTRICT;


--
-- Name: RecipeAugmentation FK_RecipeAugmentation_Recipe_RecipeId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeAugmentation"
    ADD CONSTRAINT "FK_RecipeAugmentation_Recipe_RecipeId" FOREIGN KEY ("RecipeId") REFERENCES recipe."Recipe"("Id") ON DELETE CASCADE;


--
-- Name: RecipeAugmentation FK_RecipeAugmentation_Reference_CurationStatusId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeAugmentation"
    ADD CONSTRAINT "FK_RecipeAugmentation_Reference_CurationStatusId" FOREIGN KEY ("CurationStatusId") REFERENCES reference."Reference"("Id") ON DELETE RESTRICT;


--
-- Name: RecipeCategory FK_RecipeCategory_Category_CategoryEntityId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeCategory"
    ADD CONSTRAINT "FK_RecipeCategory_Category_CategoryEntityId" FOREIGN KEY ("CategoryEntityId") REFERENCES recipe."Category"("Id");


--
-- Name: RecipeCategory FK_RecipeCategory_Recipe_RecipeId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeCategory"
    ADD CONSTRAINT "FK_RecipeCategory_Recipe_RecipeId" FOREIGN KEY ("RecipeId") REFERENCES recipe."Recipe"("Id") ON DELETE CASCADE;


--
-- Name: RecipeCategory FK_RecipeCategory_Reference_CategoryId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeCategory"
    ADD CONSTRAINT "FK_RecipeCategory_Reference_CategoryId" FOREIGN KEY ("CategoryId") REFERENCES reference."Reference"("Id") ON DELETE RESTRICT;


--
-- Name: RecipeComment FK_RecipeComment_Person_AuthorId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeComment"
    ADD CONSTRAINT "FK_RecipeComment_Person_AuthorId" FOREIGN KEY ("AuthorId") REFERENCES person."Person"("Id") ON DELETE RESTRICT;


--
-- Name: RecipeComment FK_RecipeComment_Recipe_RecipeId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeComment"
    ADD CONSTRAINT "FK_RecipeComment_Recipe_RecipeId" FOREIGN KEY ("RecipeId") REFERENCES recipe."Recipe"("Id") ON DELETE CASCADE;


--
-- Name: RecipeImageCandidate FK_RecipeImageCandidate_Recipe_RecipeId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeImageCandidate"
    ADD CONSTRAINT "FK_RecipeImageCandidate_Recipe_RecipeId" FOREIGN KEY ("RecipeId") REFERENCES recipe."Recipe"("Id") ON DELETE CASCADE;


--
-- Name: RecipeIngredient FK_RecipeIngredient_Ingredient_IngredientEntityId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeIngredient"
    ADD CONSTRAINT "FK_RecipeIngredient_Ingredient_IngredientEntityId" FOREIGN KEY ("IngredientEntityId") REFERENCES recipe."Ingredient"("Id");


--
-- Name: RecipeIngredient FK_RecipeIngredient_Ingredient_IngredientId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeIngredient"
    ADD CONSTRAINT "FK_RecipeIngredient_Ingredient_IngredientId" FOREIGN KEY ("IngredientId") REFERENCES recipe."Ingredient"("Id") ON DELETE RESTRICT;


--
-- Name: RecipeIngredient FK_RecipeIngredient_Measurement_MeasurementId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeIngredient"
    ADD CONSTRAINT "FK_RecipeIngredient_Measurement_MeasurementId" FOREIGN KEY ("MeasurementId") REFERENCES measurement."Measurement"("Id") ON DELETE RESTRICT;


--
-- Name: RecipeIngredient FK_RecipeIngredient_Recipe_RecipeId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeIngredient"
    ADD CONSTRAINT "FK_RecipeIngredient_Recipe_RecipeId" FOREIGN KEY ("RecipeId") REFERENCES recipe."Recipe"("Id") ON DELETE CASCADE;


--
-- Name: RecipeNote FK_RecipeNote_Person_AuthorId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeNote"
    ADD CONSTRAINT "FK_RecipeNote_Person_AuthorId" FOREIGN KEY ("AuthorId") REFERENCES person."Person"("Id") ON DELETE RESTRICT;


--
-- Name: RecipeNote FK_RecipeNote_Recipe_RecipeId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeNote"
    ADD CONSTRAINT "FK_RecipeNote_Recipe_RecipeId" FOREIGN KEY ("RecipeId") REFERENCES recipe."Recipe"("Id") ON DELETE CASCADE;


--
-- Name: RecipeNutrition FK_RecipeNutrition_Nutrient_NutrientId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeNutrition"
    ADD CONSTRAINT "FK_RecipeNutrition_Nutrient_NutrientId" FOREIGN KEY ("NutrientId") REFERENCES nutrient."Nutrient"("Id") ON DELETE RESTRICT;


--
-- Name: RecipeNutrition FK_RecipeNutrition_Recipe_RecipeId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeNutrition"
    ADD CONSTRAINT "FK_RecipeNutrition_Recipe_RecipeId" FOREIGN KEY ("RecipeId") REFERENCES recipe."Recipe"("Id") ON DELETE CASCADE;


--
-- Name: RecipeRating FK_RecipeRating_Person_RaterId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeRating"
    ADD CONSTRAINT "FK_RecipeRating_Person_RaterId" FOREIGN KEY ("RaterId") REFERENCES person."Person"("Id") ON DELETE RESTRICT;


--
-- Name: RecipeRating FK_RecipeRating_Recipe_RecipeId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeRating"
    ADD CONSTRAINT "FK_RecipeRating_Recipe_RecipeId" FOREIGN KEY ("RecipeId") REFERENCES recipe."Recipe"("Id") ON DELETE CASCADE;


--
-- Name: RecipeSettings FK_RecipeSettings_Recipe_RecipeId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeSettings"
    ADD CONSTRAINT "FK_RecipeSettings_Recipe_RecipeId" FOREIGN KEY ("RecipeId") REFERENCES recipe."Recipe"("Id") ON DELETE CASCADE;


--
-- Name: RecipeShareToken FK_RecipeShareToken_Recipe_RecipeId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeShareToken"
    ADD CONSTRAINT "FK_RecipeShareToken_Recipe_RecipeId" FOREIGN KEY ("RecipeId") REFERENCES recipe."Recipe"("Id") ON DELETE CASCADE;


--
-- Name: RecipeStep FK_RecipeStep_Recipe_RecipeId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeStep"
    ADD CONSTRAINT "FK_RecipeStep_Recipe_RecipeId" FOREIGN KEY ("RecipeId") REFERENCES recipe."Recipe"("Id") ON DELETE CASCADE;


--
-- Name: RecipeStep FK_RecipeStep_Reference_StepTypeId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeStep"
    ADD CONSTRAINT "FK_RecipeStep_Reference_StepTypeId" FOREIGN KEY ("StepTypeId") REFERENCES reference."Reference"("Id") ON DELETE RESTRICT;


--
-- Name: RecipeSubstitutionStepEffect FK_RecipeSubstitutionStepEffect_RecipeSubstitution_RecipeSubst~; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeSubstitutionStepEffect"
    ADD CONSTRAINT "FK_RecipeSubstitutionStepEffect_RecipeSubstitution_RecipeSubst~" FOREIGN KEY ("RecipeSubstitutionId") REFERENCES recipe."RecipeSubstitution"("Id") ON DELETE CASCADE;


--
-- Name: RecipeSubstitution FK_RecipeSubstitution_Ingredient_IngredientId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeSubstitution"
    ADD CONSTRAINT "FK_RecipeSubstitution_Ingredient_IngredientId" FOREIGN KEY ("IngredientId") REFERENCES recipe."Ingredient"("Id") ON DELETE RESTRICT;


--
-- Name: RecipeSubstitution FK_RecipeSubstitution_Ingredient_SubstituteIngredientId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeSubstitution"
    ADD CONSTRAINT "FK_RecipeSubstitution_Ingredient_SubstituteIngredientId" FOREIGN KEY ("SubstituteIngredientId") REFERENCES recipe."Ingredient"("Id") ON DELETE RESTRICT;


--
-- Name: RecipeSubstitution FK_RecipeSubstitution_Measurement_SubstituteMeasurementId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeSubstitution"
    ADD CONSTRAINT "FK_RecipeSubstitution_Measurement_SubstituteMeasurementId" FOREIGN KEY ("SubstituteMeasurementId") REFERENCES measurement."Measurement"("Id") ON DELETE RESTRICT;


--
-- Name: RecipeSubstitution FK_RecipeSubstitution_Recipe_RecipeId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeSubstitution"
    ADD CONSTRAINT "FK_RecipeSubstitution_Recipe_RecipeId" FOREIGN KEY ("RecipeId") REFERENCES recipe."Recipe"("Id") ON DELETE CASCADE;


--
-- Name: RecipeSubstitution FK_RecipeSubstitution_Reference_CurationStatusId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeSubstitution"
    ADD CONSTRAINT "FK_RecipeSubstitution_Reference_CurationStatusId" FOREIGN KEY ("CurationStatusId") REFERENCES reference."Reference"("Id") ON DELETE RESTRICT;


--
-- Name: RecipeTag FK_RecipeTag_Recipe_RecipeId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeTag"
    ADD CONSTRAINT "FK_RecipeTag_Recipe_RecipeId" FOREIGN KEY ("RecipeId") REFERENCES recipe."Recipe"("Id") ON DELETE CASCADE;


--
-- Name: RecipeTag FK_RecipeTag_Reference_TagId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeTag"
    ADD CONSTRAINT "FK_RecipeTag_Reference_TagId" FOREIGN KEY ("TagId") REFERENCES reference."Reference"("Id") ON DELETE RESTRICT;


--
-- Name: RecipeTag FK_RecipeTag_Tag_TagEntityId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeTag"
    ADD CONSTRAINT "FK_RecipeTag_Tag_TagEntityId" FOREIGN KEY ("TagEntityId") REFERENCES recipe."Tag"("Id");


--
-- Name: RecipeTimelineEvent FK_RecipeTimelineEvent_Person_ActorId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeTimelineEvent"
    ADD CONSTRAINT "FK_RecipeTimelineEvent_Person_ActorId" FOREIGN KEY ("ActorId") REFERENCES person."Person"("Id") ON DELETE RESTRICT;


--
-- Name: RecipeTimelineEvent FK_RecipeTimelineEvent_Recipe_RecipeId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeTimelineEvent"
    ADD CONSTRAINT "FK_RecipeTimelineEvent_Recipe_RecipeId" FOREIGN KEY ("RecipeId") REFERENCES recipe."Recipe"("Id") ON DELETE CASCADE;


--
-- Name: RecipeTimelineEvent FK_RecipeTimelineEvent_Reference_EventTypeId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeTimelineEvent"
    ADD CONSTRAINT "FK_RecipeTimelineEvent_Reference_EventTypeId" FOREIGN KEY ("EventTypeId") REFERENCES reference."Reference"("Id") ON DELETE RESTRICT;


--
-- Name: RecipeTool FK_RecipeTool_Recipe_RecipeId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeTool"
    ADD CONSTRAINT "FK_RecipeTool_Recipe_RecipeId" FOREIGN KEY ("RecipeId") REFERENCES recipe."Recipe"("Id") ON DELETE CASCADE;


--
-- Name: RecipeTool FK_RecipeTool_Reference_ToolId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeTool"
    ADD CONSTRAINT "FK_RecipeTool_Reference_ToolId" FOREIGN KEY ("ToolId") REFERENCES reference."Reference"("Id") ON DELETE RESTRICT;


--
-- Name: recipe_type_index FK_RecipeTypeIndex_RecipeEntity_RecipeId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe.recipe_type_index
    ADD CONSTRAINT "FK_RecipeTypeIndex_RecipeEntity_RecipeId" FOREIGN KEY ("RecipeId") REFERENCES recipe."Recipe"("Id") ON DELETE CASCADE;


--
-- Name: recipe_type_index FK_RecipeTypeIndex_ReferenceEntity_RecipeTypeId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe.recipe_type_index
    ADD CONSTRAINT "FK_RecipeTypeIndex_ReferenceEntity_RecipeTypeId" FOREIGN KEY ("RecipeTypeId") REFERENCES reference."Reference"("Id") ON DELETE CASCADE;


--
-- Name: RecipeVariationItem FK_RecipeVariationItem_Ingredient_IngredientId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeVariationItem"
    ADD CONSTRAINT "FK_RecipeVariationItem_Ingredient_IngredientId" FOREIGN KEY ("IngredientId") REFERENCES recipe."Ingredient"("Id") ON DELETE RESTRICT;


--
-- Name: RecipeVariationItem FK_RecipeVariationItem_Ingredient_SubstituteIngredientId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeVariationItem"
    ADD CONSTRAINT "FK_RecipeVariationItem_Ingredient_SubstituteIngredientId" FOREIGN KEY ("SubstituteIngredientId") REFERENCES recipe."Ingredient"("Id") ON DELETE RESTRICT;


--
-- Name: RecipeVariationItem FK_RecipeVariationItem_Measurement_MeasurementId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeVariationItem"
    ADD CONSTRAINT "FK_RecipeVariationItem_Measurement_MeasurementId" FOREIGN KEY ("MeasurementId") REFERENCES measurement."Measurement"("Id") ON DELETE SET NULL;


--
-- Name: RecipeVariationItem FK_RecipeVariationItem_RecipeVariation_RecipeVariationId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeVariationItem"
    ADD CONSTRAINT "FK_RecipeVariationItem_RecipeVariation_RecipeVariationId" FOREIGN KEY ("RecipeVariationId") REFERENCES recipe."RecipeVariation"("Id") ON DELETE CASCADE;


--
-- Name: RecipeVariation FK_RecipeVariation_Person_PersonId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeVariation"
    ADD CONSTRAINT "FK_RecipeVariation_Person_PersonId" FOREIGN KEY ("PersonId") REFERENCES person."Person"("Id") ON DELETE CASCADE;


--
-- Name: RecipeVariation FK_RecipeVariation_Recipe_RecipeId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."RecipeVariation"
    ADD CONSTRAINT "FK_RecipeVariation_Recipe_RecipeId" FOREIGN KEY ("RecipeId") REFERENCES recipe."Recipe"("Id") ON DELETE CASCADE;


--
-- Name: Recipe FK_Recipe_DishGroup_DishGroupId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."Recipe"
    ADD CONSTRAINT "FK_Recipe_DishGroup_DishGroupId" FOREIGN KEY ("DishGroupId") REFERENCES recipe."DishGroup"("Id") ON DELETE SET NULL;


--
-- Name: Recipe FK_Recipe_Measurement_ServingQuantityMeasurementId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."Recipe"
    ADD CONSTRAINT "FK_Recipe_Measurement_ServingQuantityMeasurementId" FOREIGN KEY ("ServingQuantityMeasurementId") REFERENCES measurement."Measurement"("Id") ON DELETE RESTRICT;


--
-- Name: Recipe FK_Recipe_Person_AuthorId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."Recipe"
    ADD CONSTRAINT "FK_Recipe_Person_AuthorId" FOREIGN KEY ("AuthorId") REFERENCES person."Person"("Id") ON DELETE RESTRICT;


--
-- Name: Recipe FK_Recipe_Recipe_ParentRecipeId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."Recipe"
    ADD CONSTRAINT "FK_Recipe_Recipe_ParentRecipeId" FOREIGN KEY ("ParentRecipeId") REFERENCES recipe."Recipe"("Id");


--
-- Name: Recipe FK_Recipe_Reference_CurationStatusId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."Recipe"
    ADD CONSTRAINT "FK_Recipe_Reference_CurationStatusId" FOREIGN KEY ("CurationStatusId") REFERENCES reference."Reference"("Id") ON DELETE RESTRICT;


--
-- Name: ScrapedDocument FK_ScrapedDocument_Recipe_RecipeId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."ScrapedDocument"
    ADD CONSTRAINT "FK_ScrapedDocument_Recipe_RecipeId" FOREIGN KEY ("RecipeId") REFERENCES recipe."Recipe"("Id") ON DELETE CASCADE;


--
-- Name: ScrapingSource FK_ScrapingSource_Person_RequestedByPersonId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."ScrapingSource"
    ADD CONSTRAINT "FK_ScrapingSource_Person_RequestedByPersonId" FOREIGN KEY ("RequestedByPersonId") REFERENCES person."Person"("Id") ON DELETE SET NULL;


--
-- Name: ScrapingSource FK_ScrapingSource_Person_ReviewedByPersonId; Type: FK CONSTRAINT; Schema: recipe; Owner: -
--

ALTER TABLE ONLY recipe."ScrapingSource"
    ADD CONSTRAINT "FK_ScrapingSource_Person_ReviewedByPersonId" FOREIGN KEY ("ReviewedByPersonId") REFERENCES person."Person"("Id") ON DELETE SET NULL;


--
-- Name: ReferenceIndex FK_ReferenceIndex_ReferenceEntity_ReferenceId; Type: FK CONSTRAINT; Schema: reference; Owner: -
--

ALTER TABLE ONLY reference."ReferenceIndex"
    ADD CONSTRAINT "FK_ReferenceIndex_ReferenceEntity_ReferenceId" FOREIGN KEY ("ReferenceId") REFERENCES reference."Reference"("Id") ON DELETE CASCADE;


--
-- Name: ReferenceIndex FK_ReferenceIndex_ReferenceGroupEntity_GroupId; Type: FK CONSTRAINT; Schema: reference; Owner: -
--

ALTER TABLE ONLY reference."ReferenceIndex"
    ADD CONSTRAINT "FK_ReferenceIndex_ReferenceGroupEntity_GroupId" FOREIGN KEY ("GroupId") REFERENCES reference."Group"("Id") ON DELETE CASCADE;


--
-- Name: GroceryConnection FK_GroceryConnection_Person_PersonId; Type: FK CONSTRAINT; Schema: shopping; Owner: -
--

ALTER TABLE ONLY shopping."GroceryConnection"
    ADD CONSTRAINT "FK_GroceryConnection_Person_PersonId" FOREIGN KEY ("PersonId") REFERENCES person."Person"("Id") ON DELETE CASCADE;


--
-- Name: HouseholdShoppingCheck FK_HouseholdShoppingCheck_Household_HouseholdId; Type: FK CONSTRAINT; Schema: shopping; Owner: -
--

ALTER TABLE ONLY shopping."HouseholdShoppingCheck"
    ADD CONSTRAINT "FK_HouseholdShoppingCheck_Household_HouseholdId" FOREIGN KEY ("HouseholdId") REFERENCES plan."Household"("Id") ON DELETE CASCADE;


--
-- Name: HouseholdShoppingCheck FK_HouseholdShoppingCheck_Person_CheckedByPersonId; Type: FK CONSTRAINT; Schema: shopping; Owner: -
--

ALTER TABLE ONLY shopping."HouseholdShoppingCheck"
    ADD CONSTRAINT "FK_HouseholdShoppingCheck_Person_CheckedByPersonId" FOREIGN KEY ("CheckedByPersonId") REFERENCES person."Person"("Id") ON DELETE SET NULL;


--
-- Name: HouseholdShoppingItem FK_HouseholdShoppingItem_Household_HouseholdId; Type: FK CONSTRAINT; Schema: shopping; Owner: -
--

ALTER TABLE ONLY shopping."HouseholdShoppingItem"
    ADD CONSTRAINT "FK_HouseholdShoppingItem_Household_HouseholdId" FOREIGN KEY ("HouseholdId") REFERENCES plan."Household"("Id") ON DELETE CASCADE;


--
-- Name: HouseholdShoppingItem FK_HouseholdShoppingItem_Ingredient_IngredientId; Type: FK CONSTRAINT; Schema: shopping; Owner: -
--

ALTER TABLE ONLY shopping."HouseholdShoppingItem"
    ADD CONSTRAINT "FK_HouseholdShoppingItem_Ingredient_IngredientId" FOREIGN KEY ("IngredientId") REFERENCES recipe."Ingredient"("Id") ON DELETE SET NULL;


--
-- Name: HouseholdShoppingItem FK_HouseholdShoppingItem_Person_CheckedByPersonId; Type: FK CONSTRAINT; Schema: shopping; Owner: -
--

ALTER TABLE ONLY shopping."HouseholdShoppingItem"
    ADD CONSTRAINT "FK_HouseholdShoppingItem_Person_CheckedByPersonId" FOREIGN KEY ("CheckedByPersonId") REFERENCES person."Person"("Id") ON DELETE SET NULL;


--
-- Name: PantryItem FK_PantryItem_Household_HouseholdId; Type: FK CONSTRAINT; Schema: shopping; Owner: -
--

ALTER TABLE ONLY shopping."PantryItem"
    ADD CONSTRAINT "FK_PantryItem_Household_HouseholdId" FOREIGN KEY ("HouseholdId") REFERENCES plan."Household"("Id") ON DELETE RESTRICT;


--
-- Name: PantryItem FK_PantryItem_Ingredient_IngredientId; Type: FK CONSTRAINT; Schema: shopping; Owner: -
--

ALTER TABLE ONLY shopping."PantryItem"
    ADD CONSTRAINT "FK_PantryItem_Ingredient_IngredientId" FOREIGN KEY ("IngredientId") REFERENCES recipe."Ingredient"("Id") ON DELETE RESTRICT;


--
-- Name: PantryItem FK_PantryItem_Measurement_MeasurementId; Type: FK CONSTRAINT; Schema: shopping; Owner: -
--

ALTER TABLE ONLY shopping."PantryItem"
    ADD CONSTRAINT "FK_PantryItem_Measurement_MeasurementId" FOREIGN KEY ("MeasurementId") REFERENCES measurement."Measurement"("Id") ON DELETE RESTRICT;


--
-- Name: PantryItem FK_PantryItem_Plan_PlanId; Type: FK CONSTRAINT; Schema: shopping; Owner: -
--

ALTER TABLE ONLY shopping."PantryItem"
    ADD CONSTRAINT "FK_PantryItem_Plan_PlanId" FOREIGN KEY ("PlanId") REFERENCES plan."Plan"("Id") ON DELETE RESTRICT;


--
-- Name: PantryItem FK_PantryItem_Reference_ItemStatusTypeId; Type: FK CONSTRAINT; Schema: shopping; Owner: -
--

ALTER TABLE ONLY shopping."PantryItem"
    ADD CONSTRAINT "FK_PantryItem_Reference_ItemStatusTypeId" FOREIGN KEY ("ItemStatusTypeId") REFERENCES reference."Reference"("Id") ON DELETE RESTRICT;


--
-- Name: PantryItem FK_PantryItem_ShoppingTrip_ShoppingTripId; Type: FK CONSTRAINT; Schema: shopping; Owner: -
--

ALTER TABLE ONLY shopping."PantryItem"
    ADD CONSTRAINT "FK_PantryItem_ShoppingTrip_ShoppingTripId" FOREIGN KEY ("ShoppingTripId") REFERENCES shopping."ShoppingTrip"("Id") ON DELETE SET NULL;


--
-- Name: ShoppingListCategory FK_ShoppingListCategory_Household_HouseholdId; Type: FK CONSTRAINT; Schema: shopping; Owner: -
--

ALTER TABLE ONLY shopping."ShoppingListCategory"
    ADD CONSTRAINT "FK_ShoppingListCategory_Household_HouseholdId" FOREIGN KEY ("HouseholdId") REFERENCES plan."Household"("Id") ON DELETE RESTRICT;


--
-- Name: ShoppingListItem FK_ShoppingListItem_Ingredient_IngredientId; Type: FK CONSTRAINT; Schema: shopping; Owner: -
--

ALTER TABLE ONLY shopping."ShoppingListItem"
    ADD CONSTRAINT "FK_ShoppingListItem_Ingredient_IngredientId" FOREIGN KEY ("IngredientId") REFERENCES recipe."Ingredient"("Id") ON DELETE RESTRICT;


--
-- Name: ShoppingListItem FK_ShoppingListItem_Measurement_MeasurementId; Type: FK CONSTRAINT; Schema: shopping; Owner: -
--

ALTER TABLE ONLY shopping."ShoppingListItem"
    ADD CONSTRAINT "FK_ShoppingListItem_Measurement_MeasurementId" FOREIGN KEY ("MeasurementId") REFERENCES measurement."Measurement"("Id") ON DELETE RESTRICT;


--
-- Name: ShoppingListItem FK_ShoppingListItem_Recipe_RecipeId; Type: FK CONSTRAINT; Schema: shopping; Owner: -
--

ALTER TABLE ONLY shopping."ShoppingListItem"
    ADD CONSTRAINT "FK_ShoppingListItem_Recipe_RecipeId" FOREIGN KEY ("RecipeId") REFERENCES recipe."Recipe"("Id") ON DELETE RESTRICT;


--
-- Name: ShoppingListItem FK_ShoppingListItem_ShoppingListCategory_CategoryId; Type: FK CONSTRAINT; Schema: shopping; Owner: -
--

ALTER TABLE ONLY shopping."ShoppingListItem"
    ADD CONSTRAINT "FK_ShoppingListItem_ShoppingListCategory_CategoryId" FOREIGN KEY ("CategoryId") REFERENCES shopping."ShoppingListCategory"("Id") ON DELETE SET NULL;


--
-- Name: ShoppingListItem FK_ShoppingListItem_ShoppingList_ShoppingListId; Type: FK CONSTRAINT; Schema: shopping; Owner: -
--

ALTER TABLE ONLY shopping."ShoppingListItem"
    ADD CONSTRAINT "FK_ShoppingListItem_ShoppingList_ShoppingListId" FOREIGN KEY ("ShoppingListId") REFERENCES shopping."ShoppingList"("Id") ON DELETE CASCADE;


--
-- Name: ShoppingListLabel FK_ShoppingListLabel_Reference_LabelId; Type: FK CONSTRAINT; Schema: shopping; Owner: -
--

ALTER TABLE ONLY shopping."ShoppingListLabel"
    ADD CONSTRAINT "FK_ShoppingListLabel_Reference_LabelId" FOREIGN KEY ("LabelId") REFERENCES reference."Reference"("Id") ON DELETE RESTRICT;


--
-- Name: ShoppingListLabel FK_ShoppingListLabel_ShoppingList_ShoppingListId; Type: FK CONSTRAINT; Schema: shopping; Owner: -
--

ALTER TABLE ONLY shopping."ShoppingListLabel"
    ADD CONSTRAINT "FK_ShoppingListLabel_ShoppingList_ShoppingListId" FOREIGN KEY ("ShoppingListId") REFERENCES shopping."ShoppingList"("Id") ON DELETE CASCADE;


--
-- Name: ShoppingListShares FK_ShoppingListShares_Person_PersonId; Type: FK CONSTRAINT; Schema: shopping; Owner: -
--

ALTER TABLE ONLY shopping."ShoppingListShares"
    ADD CONSTRAINT "FK_ShoppingListShares_Person_PersonId" FOREIGN KEY ("PersonId") REFERENCES person."Person"("Id") ON DELETE CASCADE;


--
-- Name: ShoppingListShares FK_ShoppingListShares_ShoppingList_ShoppingListId; Type: FK CONSTRAINT; Schema: shopping; Owner: -
--

ALTER TABLE ONLY shopping."ShoppingListShares"
    ADD CONSTRAINT "FK_ShoppingListShares_ShoppingList_ShoppingListId" FOREIGN KEY ("ShoppingListId") REFERENCES shopping."ShoppingList"("Id") ON DELETE CASCADE;


--
-- Name: ShoppingList FK_ShoppingList_Household_HouseholdId; Type: FK CONSTRAINT; Schema: shopping; Owner: -
--

ALTER TABLE ONLY shopping."ShoppingList"
    ADD CONSTRAINT "FK_ShoppingList_Household_HouseholdId" FOREIGN KEY ("HouseholdId") REFERENCES plan."Household"("Id") ON DELETE RESTRICT;


--
-- Name: ShoppingList FK_ShoppingList_Person_AuthorId; Type: FK CONSTRAINT; Schema: shopping; Owner: -
--

ALTER TABLE ONLY shopping."ShoppingList"
    ADD CONSTRAINT "FK_ShoppingList_Person_AuthorId" FOREIGN KEY ("AuthorId") REFERENCES person."Person"("Id") ON DELETE RESTRICT;


--
-- Name: ShoppingList FK_ShoppingList_ShoppingListGroup_ShoppingListGroupId; Type: FK CONSTRAINT; Schema: shopping; Owner: -
--

ALTER TABLE ONLY shopping."ShoppingList"
    ADD CONSTRAINT "FK_ShoppingList_ShoppingListGroup_ShoppingListGroupId" FOREIGN KEY ("ShoppingListGroupId") REFERENCES shopping."ShoppingListGroup"("Id") ON DELETE RESTRICT;


--
-- Name: ShoppingPreference FK_ShoppingPreference_Person_PersonId; Type: FK CONSTRAINT; Schema: shopping; Owner: -
--

ALTER TABLE ONLY shopping."ShoppingPreference"
    ADD CONSTRAINT "FK_ShoppingPreference_Person_PersonId" FOREIGN KEY ("PersonId") REFERENCES person."Person"("Id") ON DELETE CASCADE;


--
-- Name: shopping_trip_meal_index FK_ShoppingTripMealIndex_MealEntity_MealId; Type: FK CONSTRAINT; Schema: shopping; Owner: -
--

ALTER TABLE ONLY shopping.shopping_trip_meal_index
    ADD CONSTRAINT "FK_ShoppingTripMealIndex_MealEntity_MealId" FOREIGN KEY ("MealId") REFERENCES plan."Meal"("Id") ON DELETE CASCADE;


--
-- Name: shopping_trip_meal_index FK_ShoppingTripMealIndex_ShoppingTripEntity_ShoppingTripId; Type: FK CONSTRAINT; Schema: shopping; Owner: -
--

ALTER TABLE ONLY shopping.shopping_trip_meal_index
    ADD CONSTRAINT "FK_ShoppingTripMealIndex_ShoppingTripEntity_ShoppingTripId" FOREIGN KEY ("ShoppingTripId") REFERENCES shopping."ShoppingTrip"("Id") ON DELETE CASCADE;


--
-- Name: ShoppingTrip FK_ShoppingTrip_Person_PersonId; Type: FK CONSTRAINT; Schema: shopping; Owner: -
--

ALTER TABLE ONLY shopping."ShoppingTrip"
    ADD CONSTRAINT "FK_ShoppingTrip_Person_PersonId" FOREIGN KEY ("PersonId") REFERENCES person."Person"("Id") ON DELETE RESTRICT;


--
-- Name: ShoppingTrip FK_ShoppingTrip_Reference_StatusId; Type: FK CONSTRAINT; Schema: shopping; Owner: -
--

ALTER TABLE ONLY shopping."ShoppingTrip"
    ADD CONSTRAINT "FK_ShoppingTrip_Reference_StatusId" FOREIGN KEY ("StatusId") REFERENCES reference."Reference"("Id") ON DELETE RESTRICT;


--
-- PostgreSQL database dump complete
--

\unrestrict zrzTvLEBHyks87WNV3hSlfsJ4Avqiy7qsdfUPCYDvFgIM36xDJq8rCc0gKyNlrD

