export interface RestrictionCategoryModel {
  id: number;
  name: string;
  description?: string;
  criteriaCount: number;
}

export interface RestrictionGroupModel {
  id: number;
  name: string;
  description?: string;
  categories: RestrictionCategoryModel[];
}

export interface RestrictionCriterionModel {
  id: number;
  restrictionTypeId: number;
  ingredientId?: number;
  ingredientName?: string;
  ingredientPattern?: string;
  nutrientId?: number;
  nutrientName?: string;
  maxAmountPerServing?: number;
  severity: number;
  notes?: string;
}

export interface SaveRestrictionCriterionRequest {
  ingredientId?: number;
  ingredientPattern?: string;
  nutrientId?: number;
  maxAmountPerServing?: number;
  severity: number;
  notes?: string;
}

export interface DietAllergyTierTypeCount {
  typeId: number;
  name: string;
  approved: number;
  shown: number;
  heldByRules: number;
  heldByWords: number;
  heldIncomplete: number;
  heldNotSecondRead: number;
  heldSecondUnread: number;
  heldBySecondReader: number;
  heldThirdUnread: number;
  heldByThirdReader: number;
  thirdReadings: number;
  thirdCurrent: number;
  heldByLinkWords?: number;
  secondReadBy?: string[];
  minimumSeverity?: number;
}

export interface DietAllergyTierReport {
  tierOn: boolean;
  secondGateOn: boolean;
  allergyTypes: string[];
  severeTypes: string[];
  unclassed: string[];
  thirdReadings: number;
  thirdReadingsCurrent: number;
  workList: number;
  workListApproved: number;
  types: DietAllergyTierTypeCount[];
}
