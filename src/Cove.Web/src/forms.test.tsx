import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { ConfirmButton, Form, SelectField, TextField, type Problem } from './components/forms';
import { renderApp } from './test/render';

function show(onSubmit: () => Problem) {
  const submitted = vi.fn(onSubmit);
  render(
    <Form label="Add a thing" submit="Add" onSubmit={submitted}>
      <TextField name="name" text="Name" required />
      <TextField name="days" text="Days" type="number" />
      <SelectField name="kind" text="Kind" required empty="Choose" options={[{ value: 'a', text: 'A' }]} />
    </Form>,
  );
  return { user: userEvent.setup(), submitted };
}
const add = () => screen.getByRole('button', { name: 'Add' });

describe('a form with something wrong', () => {
  it('names the field that is missing, moves there and does not submit', async () => {
    const { user, submitted } = show(() => undefined);
    await user.click(add());
    const name = screen.getByLabelText('Name');
    expect(name).toBeInvalid();
    expect(name).toHaveFocus();
    expect(name).toHaveAccessibleDescription('Fill this in.');
    await user.type(name, 'x');
    expect(name).not.toHaveAttribute('aria-invalid');
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    await user.click(add());
    expect(screen.getByLabelText('Kind')).toHaveAccessibleDescription('Choose one.');
    expect(submitted).not.toHaveBeenCalled();
  });

  it('shows what the page finds wrong under the field it names', async () => {
    const { user } = show(() => ({ field: 'days', message: 'From 0 to 3650' }));
    await user.type(screen.getByLabelText('Name'), 'x');
    await user.selectOptions(screen.getByLabelText('Kind'), 'a');
    await user.click(add());
    const days = screen.getByLabelText('Days (optional)');
    expect(days).toHaveFocus();
    expect(days).toHaveAttribute('aria-invalid', 'true');
    expect(days).toHaveAccessibleDescription('From 0 to 3650');
    expect(screen.getByLabelText('Name')).not.toHaveAttribute('aria-invalid');
  });

  it.each<Problem>(['Two things clash', { field: 'gone', message: 'Two things clash' }])(
    'still shows a problem that belongs to no field on the form',
    async (problem) => {
      const { user } = show(() => problem);
      await user.type(screen.getByLabelText('Name'), 'x');
      await user.selectOptions(screen.getByLabelText('Kind'), 'a');
      await user.click(add());
      expect(screen.getByRole('alert')).toHaveTextContent('Two things clash');
    },
  );
});

describe('a number that is not whole', () => {
  const mark = (wholeNumbers: boolean) => {
    const submitted = vi.fn(() => ({ field: 'days', message: 'A whole number of days' }));
    render(
      <Form label="Add a thing" submit="Add" wholeNumbers={wholeNumbers} onSubmit={submitted}>
        <TextField name="days" text="Days" type="number" />
      </Form>,
    );
    return submitted;
  };

  it("gets the page's own sentence where the page checks it", async () => {
    const submitted = mark(true);
    const user = userEvent.setup();
    await user.type(screen.getByLabelText('Days (optional)'), '2.5');
    await user.click(add());
    expect(submitted).toHaveBeenCalledOnce();
    expect(screen.getByLabelText('Days (optional)')).toHaveAccessibleDescription('A whole number of days');
  });

  it('is refused by the browser everywhere else', async () => {
    const submitted = mark(false);
    const user = userEvent.setup();
    await user.type(screen.getByLabelText('Days (optional)'), '2.5');
    await user.click(add());
    expect(submitted).not.toHaveBeenCalled();
    expect(screen.getByLabelText('Days (optional)')).toBeInvalid();
  });

  it('never reaches the page when the browser cannot read it, because the page would see an empty field', async () => {
    const submitted = mark(true);
    const days = screen.getByLabelText('Days (optional)');
    Object.defineProperty(days, 'validity', { value: { valid: false, badInput: true, stepMismatch: false } });
    await userEvent.setup().click(add());
    expect(submitted).not.toHaveBeenCalled();
    expect(days).toHaveAttribute('aria-invalid', 'true');
  });
});

describe('the forecast of a milestone', () => {
  it('moves to the date when it is wrong', async () => {
    const { user } = renderApp('/plan?milestone=client-rollout');
    const panel = within(await screen.findByRole('dialog'));
    await user.click(panel.getByRole('button', { name: 'Preview the effect' }));
    const date = panel.getByLabelText('New forecast');
    expect(date).toHaveFocus();
    expect(date).toHaveAccessibleDescription('This is already the forecast');
  });
});

describe('a confirm step', () => {
  it.each(['Cancel', 'Escape'])('closes with %s and gives the focus back to its button', async (way) => {
    const act = vi.fn();
    const outer = vi.fn();
    document.addEventListener('keydown', outer);
    render(<ConfirmButton text="Go" question="Sure?" pending={false} onConfirm={act} />);
    const user = userEvent.setup();
    expect(document.body).toHaveFocus();
    await user.click(screen.getByRole('button', { name: 'Go' }));
    if (way === 'Escape') await user.keyboard('{Escape}');
    else await user.click(screen.getByRole('button', { name: 'Cancel' }));
    document.removeEventListener('keydown', outer);
    expect(screen.queryByRole('group')).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Go' })).toHaveFocus();
    expect(act).not.toHaveBeenCalled();
    // Escape closes this step and nothing around it.
    expect(outer).not.toHaveBeenCalled();
  });
});

describe('the bright button', () => {
  it('is not what a form gets unless it asks', () => {
    show(() => undefined);
    expect(add()).not.toHaveClass('btn-primary');
  });

  it.each([true, false])('is never a confirm step (removes: %s)', async (removes) => {
    const act = vi.fn();
    render(<ConfirmButton text="Go" question="Sure?" pending={false} removes={removes} onConfirm={act} />);
    const user = userEvent.setup();
    expect(screen.getByRole('button', { name: 'Go' })).not.toHaveClass('btn-primary');
    await user.click(screen.getByRole('button', { name: 'Go' }));
    const step = within(screen.getByRole('group', { name: 'Sure?' }));
    expect(step.getByRole('button', { name: 'Cancel' })).toHaveFocus();
    const go = step.getByRole('button', { name: 'Go' });
    expect(go).not.toHaveClass('btn-primary');
    expect(go.classList.contains('btn-danger-fill')).toBe(removes);
    await user.click(go);
    expect(act).toHaveBeenCalledOnce();
  });
});
