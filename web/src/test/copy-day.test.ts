import { describe, expect, it } from "vitest";
import { copyDayRules } from "../pages/TeacherArea";

const rule = (dayOfWeek: string, startLocal: string, endLocal: string, mode = "Online") => ({ id: `${dayOfWeek}${startLocal}`, dayOfWeek, startLocal, endLocal, mode });

describe("copyDayRules", () => {
  const rules = [rule("Sunday", "16:00:00", "20:00:00"), rule("Sunday", "09:00:00", "11:00:00", "Home"), rule("Monday", "16:00:00", "20:00:00")];

  it("copies every rule of the source day to each target day", () => {
    const added = copyDayRules(rules, "Sunday", ["Tuesday", "Wednesday"]);
    expect(added).toHaveLength(4);
    expect(added.filter(x => x.dayOfWeek === "Tuesday").map(x => x.startLocal).sort()).toEqual(["09:00:00", "16:00:00"]);
    expect(added.every(x => x.id === undefined)).toBe(true);
  });

  it("skips a rule the target day already has and ignores the source day itself", () => {
    const added = copyDayRules(rules, "Sunday", ["Monday", "Sunday"]);
    expect(added).toHaveLength(1);
    expect(added[0]).toMatchObject({ dayOfWeek: "Monday", startLocal: "09:00:00", mode: "Home" });
  });

  it("returns nothing when the source day has no rules", () => {
    expect(copyDayRules(rules, "Friday", ["Saturday"])).toEqual([]);
  });
});
