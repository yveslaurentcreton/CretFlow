// Every text a user reads comes from the message catalogue (src/messages/en.json).
// This rule reports text written straight into JSX: text between tags, string
// expressions between tags, and strings in attributes that a user reads or hears.

const userVisibleAttributes = new Set([
  'alt',
  'aria-description',
  'aria-label',
  'aria-placeholder',
  'aria-roledescription',
  'aria-valuetext',
  'label',
  'placeholder',
  'title',
]);

const letter = /\p{L}/u;

function isTextLiteral(node) {
  if (node.type === 'Literal') {
    return typeof node.value === 'string' && letter.test(node.value);
  }

  if (node.type === 'TemplateLiteral') {
    return node.quasis.some((quasi) => letter.test(quasi.value.cooked ?? quasi.value.raw));
  }

  return false;
}

function hasTextLiteral(expression) {
  if (isTextLiteral(expression)) {
    return true;
  }

  if (expression.type === 'ConditionalExpression') {
    return hasTextLiteral(expression.consequent) || hasTextLiteral(expression.alternate);
  }

  if (expression.type === 'LogicalExpression') {
    return hasTextLiteral(expression.left) || hasTextLiteral(expression.right);
  }

  return false;
}

export const noLiteralUiText = {
  meta: {
    type: 'problem',
    docs: { description: 'Require user-visible JSX text to come from the message catalogue' },
    schema: [],
    messages: {
      text: 'Text in JSX must come from the message catalogue: add it to src/messages/en.json and use t().',
      attribute: 'The "{{name}}" attribute is read by users: take its text from the message catalogue with t().',
    },
  },
  create(context) {
    return {
      JSXText(node) {
        if (letter.test(node.value)) {
          context.report({ node, messageId: 'text' });
        }
      },
      JSXExpressionContainer(node) {
        const isChild = node.parent.type === 'JSXElement' || node.parent.type === 'JSXFragment';
        if (isChild && hasTextLiteral(node.expression)) {
          context.report({ node, messageId: 'text' });
        }
      },
      JSXAttribute(node) {
        const name = node.name.type === 'JSXIdentifier' ? node.name.name : `${node.name.namespace.name}:${node.name.name.name}`;
        if (!userVisibleAttributes.has(name) || node.value === null) {
          return;
        }

        const value = node.value.type === 'JSXExpressionContainer' ? node.value.expression : node.value;
        if (hasTextLiteral(value)) {
          context.report({ node, messageId: 'attribute', data: { name } });
        }
      },
    };
  },
};

export const cretflowPlugin = {
  meta: { name: 'cretflow' },
  rules: { 'no-literal-ui-text': noLiteralUiText },
};
