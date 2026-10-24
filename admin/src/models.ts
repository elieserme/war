export interface Color {
  id?: string;
  name: string;
  rgb: string;
}

export interface Model {
  id?: string;
  name: string;
}

export interface Brand {
  id?: string;
  name: string;
  models: Model[];
}

export interface Store {
  id?: string;
  name: string;
  // Optional, kept without punctuation (numeric or alphanumeric)
  cnpj: string | null;
}
