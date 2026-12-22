/** Whether the reader's system asks for less motion. Read each time, so a change to it counts at once. */
export const reducedMotion = (): boolean => matchMedia('(prefers-reduced-motion: reduce)').matches
