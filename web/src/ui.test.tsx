import { describe, expect, it } from 'vitest';
import { render, screen } from '@testing-library/react';
import { Info } from './ui';

describe('Oberflächen-Bausteine', () => {
  it('Info zeigt Hinweise mit passender Farbe', () => {
    render(<Info tone="error">Etwas ist schiefgegangen</Info>);
    const box = screen.getByText('Etwas ist schiefgegangen');
    expect(box.className).toBe('alert error');
  });
});
