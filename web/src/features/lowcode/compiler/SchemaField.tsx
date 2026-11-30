import { createSchemaField } from '@formily/react';
import {
  ArrayTable,
  Checkbox,
  DatePicker,
  FormGrid,
  FormItem,
  FormLayout,
  Input,
  NumberPicker,
  Radio,
  Select,
  Switch,
} from '@formily/antd-v5';
import { Card } from 'antd';

export const LowCodeSchemaField = createSchemaField({
  components: {
    ArrayTable,
    Card,
    Checkbox,
    DatePicker,
    FormGrid,
    FormItem,
    FormLayout,
    Input,
    NumberPicker,
    Radio,
    Select,
    Switch,
  },
});
