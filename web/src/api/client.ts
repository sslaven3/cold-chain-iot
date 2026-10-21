// Thin fetch wrapper. Types mirror the OpenAPI spec (contracts/openapi/openapi.json);
// switch to generated types once the spec stabilizes.

export interface Truck {
  truckId: string
  carrierId: string
  label: string | null
  refrigerated: boolean
  createdAt: string
}

async function get<T>(path: string): Promise<T> {
  const res = await fetch(`/api${path}`)
  if (!res.ok) throw new Error(`${res.status} ${res.statusText} on ${path}`)
  return res.json() as Promise<T>
}

export const api = {
  trucks: () => get<Truck[]>('/trucks'),
}
