import { describe, expect, it } from "vitest"

import { endOfPickedDay } from "./date-picker"

describe("endOfPickedDay", () => {
  it("is the picked day's last second here, so the day itself still counts", () => {
    const end = new Date(endOfPickedDay("2026-12-31"))
    expect([end.getFullYear(), end.getMonth(), end.getDate()]).toEqual([
      2026, 11, 31,
    ])
    expect([end.getHours(), end.getMinutes(), end.getSeconds()]).toEqual([
      23, 59, 59,
    ])
  })
})
