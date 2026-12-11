\pset format unaligned
\pset tuples_only on
\pset footer off
BEGIN READ ONLY;
SELECT DISTINCT ri."RecipeId"
FROM recipe."RecipeIngredient" ri
JOIN recipe."Recipe" r ON r."Id" = ri."RecipeId"
JOIN measurement."Measurement" m ON m."Id" = ri."MeasurementId"
JOIN reference."Reference" st ON st."Id" = r."CurationStatusId"
WHERE NOT ri."IsDeleted"
  AND NOT r."IsDeleted"
  AND st."Name" <> 'Rejected'
  AND (
        ((m."Name" IN ('Piece', 'Stalk', 'Slice') OR ri."Quantity" = 0)
         AND ri."RawLine" ~* '(peck|bushel|stones?\M|fluid\s+(drams?|drachms?)\M|\mfl\.?\s*drs?\M|breakfast|dessert[- ]spoon|spoon|cup|tumbler|wine-?glass|gill|pint|quart|gallon|pound|ounce|\mlbs?\M|\mozs?\M|\mtbsp|\mtsp|\mtbp|tablespn|teaspn|\mpt\.|gram|\mgr\M|\d\s*(g|kg|lbs?|ozs?|ml)\M)')
     OR (m."Name" = 'Pound'
         AND ri."RawLine" ~* '(\d+|\m(one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve))\s*(pounds?|lbs?)\.?,?\s+(\d+|\m(one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve|thirteen|fourteen|fifteen))\s*(ounces?|ozs?)\M')
     OR (m."Name" <> 'Piece' AND ri."Quantity" > 0
         AND ri."RawLine" ~* '(pound|pint|quart|cup|ounce|gill|spoonful|cupful|\mlbs?|\mozs?)\.?\s+and\s+(an?\s+half|an?\s+quarter|an?\s+third|three[\s-]+quarters|two[\s-]+thirds|\d|one|two|three|four|five|six|an?\s+(pint|cup|gill|quart))')
     OR (m."Name" <> 'Piece' AND ri."Quantity" > 0
         AND (ri."RawLine" ~* '^\s*(\d+(\s+\d+/\d+)?|\d+/\d+|an?|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve)\s*(gallons?|gal|quarts?|qts?|pints?|pts?|gills?|jills?|(tea|coffee|breakfast)?cups?|(tea|coffee|breakfast)?cupfuls?|tumblers?|tumblerfuls?|wineglass(es)?|wineglassfuls?|tablespoons?|tablespoonfuls?|tbsps?|tbs|tbl|tablespns?|teaspoons?|teaspoonfuls?|tsps?|teaspns?|liters?|litres?|l|milliliters?|millilitres?|ml)\M\.?,?\s+(\d+(\s+\d+/\d+)?|\d+/\d+|an?|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve)\s*(gallons?|gal|quarts?|qts?|pints?|pts?|gills?|jills?|(tea|coffee|breakfast)?cups?|(tea|coffee|breakfast)?cupfuls?|tumblers?|tumblerfuls?|wineglass(es)?|wineglassfuls?|tablespoons?|tablespoonfuls?|tbsps?|tbs|tbl|tablespns?|teaspoons?|teaspoonfuls?|tsps?|teaspns?|liters?|litres?|l|milliliters?|millilitres?|ml)\M'
              OR ri."RawLine" ~* '^\s*(\d+(\s+\d+/\d+)?|\d+/\d+|an?|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve)\s*(pounds?|lbs?|ounces?|ozs?|kilograms?|kgs?|grams?|g)\M\.?,?\s+(\d+(\s+\d+/\d+)?|\d+/\d+|an?|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve)\s*(pounds?|lbs?|ounces?|ozs?|kilograms?|kgs?|grams?|g)\M'))
      )
ORDER BY 1;
ROLLBACK;
